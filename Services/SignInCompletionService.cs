using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using SecureGate1.Models;
using SecureGate1.Security;

namespace SecureGate1.Services;

public class SignInCompletionService
{
    private readonly SignInManager<ApplicationUser> _signIn;
    private readonly UserManager<ApplicationUser> _users;
    private readonly IHttpContextAccessor _http;
    private readonly TimeProvider _time;
    private readonly AuditService? _audit;
    private readonly SessionService? _sessions;
    private readonly NotificationService? _notifications;

    public SignInCompletionService(
        SignInManager<ApplicationUser> signIn,
        UserManager<ApplicationUser> users,
        IHttpContextAccessor http,
        TimeProvider time,
        AuditService? audit = null,
        SessionService? sessions = null,
        NotificationService? notifications = null)
    {
        _signIn = signIn;
        _users = users;
        _http = http;
        _time = time;
        _audit = audit;
        _sessions = sessions;
        _notifications = notifications;
    }

    public async Task IssuePreAuthAsync(ApplicationUser user, string stage)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id),
            new(ClaimTypes.Name, user.DisplayName ?? user.Email ?? user.Id),
            new(AppClaims.PreAuthStage, stage)
        };
        var identity = new ClaimsIdentity(claims, AuthSchemes.PreAuth);
        await _http.HttpContext!.SignInAsync(AuthSchemes.PreAuth, new ClaimsPrincipal(identity));
    }

    public async Task CompleteAsync(ApplicationUser user)
    {
        var http = _http.HttpContext ?? throw new InvalidOperationException("No active request.");
        await http.SignOutAsync(AuthSchemes.PreAuth);
        user.LastSignInAtUtc = _time.GetUtcNow().UtcDateTime;
        await _users.UpdateAsync(user);
        var now = _time.GetUtcNow().ToUnixTimeSeconds().ToString();

        var claims = new List<Claim>
        {
            new(AppClaims.Amr, AppClaims.Mfa),
            new(AppClaims.AuthTime, now),
            new(AppClaims.MfaTime, now)
        };

        var ip = http.Connection.RemoteIpAddress?.ToString();
        var userAgent = http.Request.Headers.UserAgent.ToString();
        var isNewDevice = false;
        ParsedUserAgent? deviceInfo = null;

        if (_sessions is not null)
        {
            var (sessionId, newDevice, device) = await _sessions.CreateSessionAsync(user.Id, ip, userAgent);
            claims.Add(new Claim(AppClaims.SessionId, sessionId));
            isNewDevice = newDevice;
            deviceInfo = device;
        }

        await _signIn.SignInWithClaimsAsync(user, isPersistent: false, claims);

        if (_audit is not null)
        {
            var parsed = deviceInfo ?? UserAgentParser.Parse(userAgent);
            var loginEventId = await _audit.WriteAsync(new AuditWrite
            {
                EventType = EventTypes.LoginSucceeded,
                Outcome = Outcomes.Success,
                ActorUserId = user.Id,
                TargetUserId = user.Id,
                SubjectIdentifier = user.Email ?? user.Id,
                Details = $"Authenticated session started ({parsed.DeviceName}, {parsed.BrowserName})."
            });

            if (isNewDevice)
            {
                var newDeviceEventId = await _audit.WriteAsync(new AuditWrite
                {
                    EventType = EventTypes.NewDeviceLogin,
                    Outcome = Outcomes.Success,
                    Severity = Severities.Medium,
                    ActorUserId = user.Id,
                    TargetUserId = user.Id,
                    SubjectIdentifier = user.Email ?? user.Id,
                    Details = $"Sign-in from a new device: {parsed.DeviceName} ({parsed.BrowserName}) from IP {ip ?? "unknown"}."
                });

                if (_notifications is not null)
                {
                    var targetUrl = await _users.IsInRoleAsync(user, Roles.Employee)
                        ? "/Employee/LoginActivity"
                        : "/Notifications/Index";
                    await _notifications.NotifyUserAsync(
                        user.Id,
                        "New device sign-in detected",
                        $"A successful sign-in occurred from {parsed.DeviceName} ({parsed.BrowserName}) at IP {ip ?? "unknown"}. If this was not you, terminate the session and report suspicious activity.",
                        NotificationCategories.NewDeviceLogin,
                        Severities.Medium,
                        targetUrl,
                        auditEventId: newDeviceEventId > 0 ? newDeviceEventId : loginEventId);
                }
            }
        }
    }

    public async Task<ApplicationUser?> GetActivePreAuthUserAsync(params string[] stages)
    {
        var http = _http.HttpContext ?? throw new InvalidOperationException("No active request.");
        var auth = await http.AuthenticateAsync(AuthSchemes.PreAuth);
        if (!auth.Succeeded)
            return null;

        var stage = auth.Principal?.FindFirst(AppClaims.PreAuthStage)?.Value;
        if (stages.Length > 0 && (stage is null || !stages.Contains(stage)))
            return null;

        var id = auth.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
        var user = id is null ? null : await _users.FindByIdAsync(id);
        if (user is not { IsActive: true })
        {
            await http.SignOutAsync(AuthSchemes.PreAuth);
            return null;
        }

        return user;
    }

    public async Task<string> LandingPageAsync(ApplicationUser user)
    {
        var isEmployee = await _users.IsInRoleAsync(user, Roles.Employee);
        if (!isEmployee)
            return "/Dashboard/Index";

        var isPrivileged = await _users.IsInRoleAsync(user, Roles.Superadmin)
            || await _users.IsInRoleAsync(user, Roles.Administrator)
            || await _users.IsInRoleAsync(user, Roles.SecurityOfficer);
        return isPrivileged ? "/Dashboard/Index" : "/Employee/Inventory/Index";
    }

    public static string LandingPage(ClaimsPrincipal principal)
    {
        var isPureEmployee = principal.IsInRole(Roles.Employee)
            && !principal.IsInRole(Roles.Superadmin)
            && !principal.IsInRole(Roles.Administrator)
            && !principal.IsInRole(Roles.SecurityOfficer);
        return isPureEmployee ? "/Employee/Inventory/Index" : "/Dashboard/Index";
    }

    public async Task RefreshStepUpAsync(ApplicationUser user)
    {
        var http = _http.HttpContext ?? throw new InvalidOperationException("No active request.");
        var authTime = http.User.FindFirst(AppClaims.AuthTime)?.Value ?? _time.GetUtcNow().ToUnixTimeSeconds().ToString();
        var now = _time.GetUtcNow().ToUnixTimeSeconds().ToString();
        var claims = new List<Claim>
        {
            new(AppClaims.Amr, AppClaims.Mfa),
            new(AppClaims.AuthTime, authTime),
            new(AppClaims.MfaTime, now)
        };
        var sid = http.User.FindFirst(AppClaims.SessionId)?.Value;
        if (!string.IsNullOrWhiteSpace(sid))
            claims.Add(new Claim(AppClaims.SessionId, sid));
        await _signIn.SignInWithClaimsAsync(user, isPersistent: false, claims);
    }
}

public class StepUpGuard
{
    private readonly SettingsService _settings;
    private readonly TimeProvider _time;

    public StepUpGuard(SettingsService settings, TimeProvider time)
    {
        _settings = settings;
        _time = time;
    }

    public async Task<bool> IsFreshAsync(ClaimsPrincipal user, CancellationToken cancellationToken = default)
    {
        var settings = await _settings.GetAsync(cancellationToken);
        var value = user.FindFirst(AppClaims.MfaTime)?.Value;
        if (!long.TryParse(value, out var unix))
            return false;
        var at = DateTimeOffset.FromUnixTimeSeconds(unix);
        return _time.GetUtcNow() - at <= TimeSpan.FromMinutes(settings.StepUpMinutes);
    }
}
