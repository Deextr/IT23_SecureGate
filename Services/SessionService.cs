using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SecureGate1.Data;
using SecureGate1.Models;
using SecureGate1.Security;

namespace SecureGate1.Services;

public sealed class ActiveSessionItem
{
    public string SessionId { get; init; } = "";
    public string DeviceName { get; init; } = "";
    public string BrowserName { get; init; } = "";
    public string IpAddress { get; init; } = "";
    public DateTime CreatedAtUtc { get; init; }
    public DateTime LastActivityAtUtc { get; init; }
    public DateTime ExpiresAtUtc { get; init; }
    public bool IsCurrent { get; init; }
}

public class SessionService
{
    private readonly IDbContextFactory<ApplicationDbContext> _factory;
    private readonly AuditService _audit;
    private readonly SecurityPolicyOptions _policy;
    private readonly TimeProvider _time;

    public SessionService(
        IDbContextFactory<ApplicationDbContext> factory,
        AuditService audit,
        IOptions<SecurityPolicyOptions> policy,
        TimeProvider time)
    {
        _factory = factory;
        _audit = audit;
        _policy = policy.Value;
        _time = time;
    }

    public async Task<(string SessionId, bool IsNewDevice, ParsedUserAgent Device)> CreateSessionAsync(
        string userId,
        string? ipAddress,
        string? userAgent,
        CancellationToken cancellationToken = default)
    {
        var parsed = UserAgentParser.Parse(userAgent);
        var now = _time.GetUtcNow().UtcDateTime;
        var sessionId = Guid.NewGuid().ToString("N");

        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        var hasPriorSessions = await db.UserSessions.AsNoTracking()
            .AnyAsync(s => s.UserId == userId, cancellationToken);
        var seenDeviceBefore = hasPriorSessions && await db.UserSessions.AsNoTracking()
            .AnyAsync(s => s.UserId == userId && s.DeviceFingerprint == parsed.Fingerprint, cancellationToken);

        db.UserSessions.Add(new UserSession
        {
            SessionId = sessionId,
            UserId = userId,
            IpAddress = AuditService.Clean(ipAddress, 45),
            UserAgent = AuditService.Clean(userAgent, 512),
            DeviceName = parsed.DeviceName,
            BrowserName = parsed.BrowserName,
            DeviceFingerprint = parsed.Fingerprint,
            CreatedAtUtc = now,
            LastActivityAtUtc = now,
            ExpiresAtUtc = now.AddHours(_policy.SessionAbsoluteHours),
            IsRevoked = false
        });
        await db.SaveChangesAsync(cancellationToken);

        return (sessionId, hasPriorSessions && !seenDeviceBefore, parsed);
    }

    public async Task<bool> ValidateAndTouchAsync(
        string userId,
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(sessionId))
            return false;

        var now = _time.GetUtcNow().UtcDateTime;
        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        var session = await db.UserSessions
            .SingleOrDefaultAsync(s => s.SessionId == sessionId && s.UserId == userId, cancellationToken);
        if (session is null || session.IsRevoked || session.ExpiresAtUtc <= now)
            return false;

        if (now - session.LastActivityAtUtc >= TimeSpan.FromMinutes(2))
        {
            session.LastActivityAtUtc = now;
            await db.SaveChangesAsync(cancellationToken);
        }

        return true;
    }

    public async Task<IReadOnlyList<ActiveSessionItem>> ListActiveAsync(
        string userId,
        string? currentSessionId,
        CancellationToken cancellationToken = default)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        var rows = await db.UserSessions.AsNoTracking()
            .Where(s => s.UserId == userId && !s.IsRevoked && s.ExpiresAtUtc > now)
            .OrderByDescending(s => s.LastActivityAtUtc)
            .ThenByDescending(s => s.CreatedAtUtc)
            .ToListAsync(cancellationToken);

        return rows
            .Select(s => new ActiveSessionItem
            {
                SessionId = s.SessionId,
                DeviceName = s.DeviceName,
                BrowserName = s.BrowserName,
                IpAddress = string.IsNullOrWhiteSpace(s.IpAddress) ? "Unknown IP" : s.IpAddress,
                CreatedAtUtc = s.CreatedAtUtc,
                LastActivityAtUtc = s.LastActivityAtUtc,
                ExpiresAtUtc = s.ExpiresAtUtc,
                IsCurrent = !string.IsNullOrEmpty(currentSessionId) && string.Equals(s.SessionId, currentSessionId, StringComparison.Ordinal)
            })
            .OrderByDescending(s => s.IsCurrent)
            .ThenByDescending(s => s.LastActivityAtUtc)
            .ToList();
    }

    public async Task<int> CountActiveAsync(string userId, CancellationToken cancellationToken = default)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        return await db.UserSessions.AsNoTracking()
            .CountAsync(s => s.UserId == userId && !s.IsRevoked && s.ExpiresAtUtc > now, cancellationToken);
    }

    public async Task<(ServiceResult Result, bool TerminatedCurrent)> TerminateSessionAsync(
        string userId,
        string sessionId,
        string? currentSessionId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
            return (ServiceResult.Fail("Session identifier is required."), false);

        var now = _time.GetUtcNow().UtcDateTime;
        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        var session = await db.UserSessions
            .SingleOrDefaultAsync(s => s.SessionId == sessionId && s.UserId == userId, cancellationToken);

        if (session is null)
            return (ServiceResult.Fail("That session was not found for your account."), false);

        if (session.IsRevoked)
            return (ServiceResult.Ok("That session was already terminated."), false);

        session.IsRevoked = true;
        session.RevokedAtUtc = now;
        session.RevokedByUserId = userId;
        session.RevocationReason = "Terminated by employee";
        await db.SaveChangesAsync(cancellationToken);

        await _audit.WriteAsync(new AuditWrite
        {
            EventType = EventTypes.SessionRevoked,
            Outcome = Outcomes.Success,
            ActorUserId = userId,
            TargetUserId = userId,
            Details = $"Session={sessionId}; Device={session.DeviceName}; Browser={session.BrowserName}; IP={session.IpAddress ?? "unknown"}"
        }, cancellationToken);

        var isCurrent = !string.IsNullOrEmpty(currentSessionId)
            && string.Equals(sessionId, currentSessionId, StringComparison.Ordinal);

        return (ServiceResult.Ok(isCurrent
            ? "Current session terminated. You have been signed out."
            : "Selected session has been terminated."), isCurrent);
    }

    public async Task<ServiceResult> TerminateOtherSessionsAsync(
        string userId,
        string? currentSessionId,
        CancellationToken cancellationToken = default)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        var others = await db.UserSessions
            .Where(s => s.UserId == userId
                && !s.IsRevoked
                && s.ExpiresAtUtc > now
                && (currentSessionId == null || s.SessionId != currentSessionId))
            .ToListAsync(cancellationToken);

        if (others.Count == 0)
            return ServiceResult.Ok("There are no other active sessions to terminate.");

        foreach (var session in others)
        {
            session.IsRevoked = true;
            session.RevokedAtUtc = now;
            session.RevokedByUserId = userId;
            session.RevocationReason = "Logged out from all other devices";
        }

        await db.SaveChangesAsync(cancellationToken);

        await _audit.WriteAsync(new AuditWrite
        {
            EventType = EventTypes.AllOtherSessionsRevoked,
            Outcome = Outcomes.Success,
            ActorUserId = userId,
            TargetUserId = userId,
            Details = $"Revoked {others.Count} other active session(s)."
        }, cancellationToken);

        return ServiceResult.Ok($"Terminated {others.Count} other active session{(others.Count == 1 ? "" : "s")}. Your current session remains active.");
    }

    public async Task RevokeSessionOnLogoutAsync(string userId, string? sessionId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(sessionId))
            return;

        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        var session = await db.UserSessions
            .SingleOrDefaultAsync(s => s.SessionId == sessionId && s.UserId == userId, cancellationToken);
        if (session is null || session.IsRevoked)
            return;

        session.IsRevoked = true;
        session.RevokedAtUtc = _time.GetUtcNow().UtcDateTime;
        session.RevokedByUserId = userId;
        session.RevocationReason = "Signed out";
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<int> RevokeAllForUserAsync(
        string userId,
        string actorUserId,
        string reason,
        CancellationToken cancellationToken = default)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        var active = await db.UserSessions
            .Where(s => s.UserId == userId && !s.IsRevoked && s.ExpiresAtUtc > now)
            .ToListAsync(cancellationToken);

        if (active.Count == 0)
            return 0;

        foreach (var session in active)
        {
            session.IsRevoked = true;
            session.RevokedAtUtc = now;
            session.RevokedByUserId = actorUserId;
            session.RevocationReason = AuditService.Clean(reason, 200) ?? "Revoked by security policy";
        }

        await db.SaveChangesAsync(cancellationToken);
        return active.Count;
    }
}

