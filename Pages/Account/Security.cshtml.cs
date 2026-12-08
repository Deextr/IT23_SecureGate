using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using SecureGate1.Models;
using SecureGate1.Security;
using SecureGate1.Services;

namespace SecureGate1.Pages.Account;

public class SecurityModel : PageModel
{
    private readonly UserManager<ApplicationUser> _users;
    private readonly MfaService _mfa;
    private readonly RecoveryCodeService _recovery;
    private readonly SignInCompletionService _completion;
    private readonly StepUpGuard _stepUp;
    private readonly AuditService _audit;
    private readonly SessionService _sessions;
    private readonly NotificationService _notifications;
    private readonly SecurityPolicyOptions _policy;

    public SecurityModel(
        UserManager<ApplicationUser> users,
        MfaService mfa,
        RecoveryCodeService recovery,
        SignInCompletionService completion,
        StepUpGuard stepUp,
        AuditService audit,
        SessionService sessions,
        NotificationService notifications,
        IOptions<SecurityPolicyOptions> policy)
    {
        _users = users;
        _mfa = mfa;
        _recovery = recovery;
        _completion = completion;
        _stepUp = stepUp;
        _audit = audit;
        _sessions = sessions;
        _notifications = notifications;
        _policy = policy.Value;
    }

    [BindProperty]
    public string CurrentPassword { get; set; } = "";

    [BindProperty]
    public string NewPassword { get; set; } = "";

    [BindProperty]
    public string ConfirmPassword { get; set; } = "";

    [BindProperty]
    public string? ReturnUrl { get; set; }

    [BindProperty]
    public string ProtectedPayload { get; set; } = "";

    [BindProperty]
    public string AuthenticatorCode { get; set; } = "";

    public bool Enrolled { get; private set; }
    public string EnrolledAtDisplay { get; private set; } = "—";
    public string LastVerifiedDisplay { get; private set; } = "—";
    public int UnusedCodes { get; private set; }
    public int ActiveSessionsCount { get; private set; }
    public string DisplayName { get; private set; } = "";
    public string AccountEmail { get; private set; } = "";
    public string RoleLabel { get; private set; } = "";
    public string AccountStatus { get; private set; } = "";
    public string LastSignInDisplay { get; private set; } = "—";
    public bool IsEmployee { get; private set; }
    public bool ShowAuthenticatorSetup { get; private set; }
    public string QrDataUri { get; private set; } = "";
    public string ManualKey { get; private set; } = "";
    public string? AuthenticatorError { get; private set; }

    public IActionResult OnGet() => RedirectToPage("/Dashboard/Index", new { profile = "open" });

    public async Task<IActionResult> OnPostPasswordAsync(CancellationToken cancellationToken)
    {
        var gate = await GateAsync();
        if (gate is not null)
            return gate;
        var user = await _users.GetUserAsync(User);
        if (user is null)
            return RedirectToPage("Login");

        var passwordError = AccountRules.Password(NewPassword, _policy);
        if (passwordError is not null)
            ModelState.AddModelError(nameof(NewPassword), passwordError);
        if (NewPassword != ConfirmPassword)
            ModelState.AddModelError(nameof(ConfirmPassword), "The passwords do not match.");
        if (!ModelState.IsValid)
            return await FinishPasswordAsync(cancellationToken);

        var changed = await _users.ChangePasswordAsync(user, CurrentPassword, NewPassword);
        if (!changed.Succeeded)
        {
            ModelState.AddModelError(string.Empty, "The password could not be changed. Verify your current password and try again.");
            return await FinishPasswordAsync(cancellationToken);
        }

        await _audit.WriteAsync(new AuditWrite
        {
            EventType = EventTypes.PasswordChanged,
            Outcome = Outcomes.Success,
            ActorUserId = user.Id,
            TargetUserId = user.Id,
            Details = "Password changed from security settings."
        }, cancellationToken);

        var currentSid = User.FindFirst(AppClaims.SessionId)?.Value;
        await _sessions.TerminateOtherSessionsAsync(user.Id, currentSid, cancellationToken);
        await _notifications.NotifyUserAsync(
            user.Id,
            "Password changed",
            "Your account password was updated and other active sessions were signed out.",
            NotificationCategories.PasswordChanged,
            Severities.Info,
            "/Dashboard/Index?profile=open",
            cancellationToken: cancellationToken);

        await _completion.RefreshStepUpAsync(user);
        TempData["Success"] = "Password changed. Other sessions for this account were signed out.";
        return RedirectAfterSecurityAction();
    }

    public async Task<IActionResult> OnPostRegenerateAsync(CancellationToken cancellationToken)
    {
        var gate = await GateAsync();
        if (gate is not null)
            return gate;
        var user = await _users.GetUserAsync(User);
        if (user is null)
            return RedirectToPage("Login");
        if (!await _mfa.IsEnrolledAsync(user.Id, cancellationToken))
        {
            TempData["Error"] = "Enroll an authenticator before creating recovery codes.";
            return RedirectAfterSecurityAction(openProfile: true);
        }

        await _recovery.RevokeUnusedAsync(user.Id, user.Id, cancellationToken);
        var codes = await _recovery.GenerateAsync(user.Id, user.Id, cancellationToken);
        await _notifications.NotifyUserAsync(
            user.Id,
            "Recovery codes regenerated",
            "A new set of one-time recovery codes was generated and previous unused codes were revoked.",
            NotificationCategories.MfaChanged,
            Severities.Medium,
            "/Dashboard/Index?profile=open",
            cancellationToken: cancellationToken);

        TempData["RecoveryCodes"] = string.Join('\n', codes);
        return RedirectToPage("RecoveryCodes");
    }

    public async Task<IActionResult> OnPostStartAuthenticatorSetupAsync(CancellationToken cancellationToken)
    {
        var gate = await GateAsync();
        if (gate is not null)
            return gate;
        var user = await _users.GetUserAsync(User);
        if (user is null)
            return RedirectToPage("Login");

        await LoadSecurityStateAsync(user, cancellationToken);
        var challenge = _mfa.BeginEnrollment(user.Id, user.Email ?? user.Id);
        ProtectedPayload = challenge.ProtectedPayload;
        ManualKey = challenge.ManualKey;
        QrDataUri = challenge.QrDataUri;
        ShowAuthenticatorSetup = true;
        return Page();
    }

    public async Task<IActionResult> OnPostConfirmAuthenticatorSetupAsync(CancellationToken cancellationToken)
    {
        var gate = await GateAsync();
        if (gate is not null)
            return gate;
        var user = await _users.GetUserAsync(User);
        if (user is null)
            return RedirectToPage("Login");

        await LoadSecurityStateAsync(user, cancellationToken);
        if (!_mfa.TryReadEnrollment(user.Id, ProtectedPayload, out var secret))
        {
            AuthenticatorError = "This authenticator setup session expired. A fresh setup key has been generated.";
            var challenge = _mfa.BeginEnrollment(user.Id, user.Email ?? user.Id);
            ProtectedPayload = challenge.ProtectedPayload;
            ManualKey = challenge.ManualKey;
            QrDataUri = challenge.QrDataUri;
            ShowAuthenticatorSetup = true;
            return Page();
        }

        var (result, codes) = await _mfa.ConfirmEnrollmentAsync(user, ProtectedPayload, AuthenticatorCode, cancellationToken);
        if (!result.Succeeded)
        {
            AuthenticatorError = result.Message;
            ManualKey = Base32.Group(Base32.Encode(secret));
            QrDataUri = _mfa.QrForSecret(user.Email ?? user.Id, secret);
            ShowAuthenticatorSetup = true;
            return Page();
        }

        TempData["RecoveryCodes"] = string.Join('\n', codes);
        return RedirectToPage("RecoveryCodes");
    }

    private async Task LoadSecurityStateAsync(ApplicationUser user, CancellationToken cancellationToken)
    {
        var (enrolled, enrolledAt, lastVerifiedAt) = await _mfa.GetEnrollmentSummaryAsync(user.Id, cancellationToken);
        Enrolled = enrolled;
        EnrolledAtDisplay = enrolledAt.HasValue ? DisplayTime.Local(enrolledAt.Value) : "—";
        LastVerifiedDisplay = lastVerifiedAt.HasValue ? DisplayTime.Local(lastVerifiedAt.Value) : "—";
        UnusedCodes = await _recovery.CountUnusedAsync(user.Id, cancellationToken);
        ActiveSessionsCount = await _sessions.CountActiveAsync(user.Id, cancellationToken);
        DisplayName = user.DisplayName;
        AccountEmail = user.Email ?? "";
        AccountStatus = user.IsActive ? "Active" : "Disabled";
        LastSignInDisplay = user.LastSignInAtUtc.HasValue ? DisplayTime.Local(user.LastSignInAtUtc.Value) : "—";
        var roles = await _users.GetRolesAsync(user);
        RoleLabel = string.Join(", ", roles.Select(Roles.DisplayName));
        IsEmployee = roles.Contains(Roles.Employee);
    }

    private async Task<IActionResult?> GateAsync()
    {
        if (await _stepUp.IsFreshAsync(User))
            return null;
        var back = LocalReturnUrl() ?? Url.Page("/Dashboard/Index", new { profile = "open" })!;
        return RedirectToPage("Reauthenticate", new { returnUrl = back });
    }

    private Task<IActionResult> FinishPasswordAsync(CancellationToken cancellationToken)
    {
        if (LocalReturnUrl() is not null)
        {
            foreach (var entry in ModelState)
            {
                foreach (var error in entry.Value.Errors)
                {
                    if (string.IsNullOrEmpty(entry.Key))
                        TempData["PasswordFormError"] = error.ErrorMessage;
                    else
                        TempData[$"PasswordFieldError_{entry.Key}"] = error.ErrorMessage;
                }
            }
            TempData["OpenProfileModal"] = true;
            return Task.FromResult(RedirectAfterSecurityAction(openProfile: true));
        }

        return Task.FromResult<IActionResult>(RedirectToPage("/Dashboard/Index", new { profile = "open" }));
    }

    private IActionResult RedirectAfterSecurityAction(bool openProfile = false)
    {
        var target = LocalReturnUrl();
        if (target is null)
            return RedirectToPage();

        if (openProfile)
            TempData["OpenProfileModal"] = true;

        var separator = target.Contains('?', StringComparison.Ordinal) ? "&" : "?";
        return LocalRedirect($"{target}{separator}profile=open");
    }

    private string? LocalReturnUrl()
    {
        if (string.IsNullOrWhiteSpace(ReturnUrl))
            return null;
        return Url.IsLocalUrl(ReturnUrl) ? ReturnUrl : null;
    }
}
