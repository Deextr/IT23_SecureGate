using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SecureGate1.Data;
using SecureGate1.Models;
using SecureGate1.Security;

namespace SecureGate1.Services;

public sealed class LoginActivityItem
{
    public long EventId { get; init; }
    public DateTime OccurredAtUtc { get; init; }
    public string EventType { get; init; } = "";
    public string ActionLabel { get; init; } = "";
    public string Status { get; init; } = "";
    public string Outcome { get; init; } = "";
    public string Severity { get; init; } = "";
    public string IpAddress { get; init; } = "";
    public string DeviceName { get; init; } = "";
    public string BrowserName { get; init; } = "";
    public string Details { get; init; } = "";
    public bool HasIncidentReport { get; init; }
}

public sealed class LoginActivityPage
{
    public IReadOnlyList<LoginActivityItem> Items { get; init; } = [];
    public int Total { get; init; }
    public int Page { get; init; }
    public int PageSize { get; init; }
    public int TotalPages => Math.Max(1, (int)Math.Ceiling(Total / (double)PageSize));
}

public class LoginActivityService
{
    private readonly ApplicationDbContext _db;
    private readonly SecurityPolicyOptions _policy;

    public LoginActivityService(ApplicationDbContext db, IOptions<SecurityPolicyOptions> policy)
    {
        _db = db;
        _policy = policy.Value;
    }

    public async Task<LoginActivityPage> SearchForEmployeeAsync(
        string userId,
        DateTime? fromUtc,
        DateTime? toExclusiveUtc,
        string? statusFilter,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        var loginTypes = EventTypes.LoginActivityTypes;
        var query = _db.AuthenticationAuditLogs.AsNoTracking()
            .Where(e => e.TargetUserId == userId && loginTypes.Contains(e.EventType));

        if (fromUtc.HasValue)
            query = query.Where(e => e.OccurredAtUtc >= fromUtc.Value);
        if (toExclusiveUtc.HasValue)
            query = query.Where(e => e.OccurredAtUtc < toExclusiveUtc.Value);

        if (string.Equals(statusFilter, "Successful", StringComparison.OrdinalIgnoreCase))
            query = query.Where(e => e.Outcome == Outcomes.Success);
        else if (string.Equals(statusFilter, "Failed", StringComparison.OrdinalIgnoreCase))
            query = query.Where(e => e.Outcome != Outcomes.Success);

        var safeSize = Math.Clamp(pageSize, 1, _policy.MaxPageSize);
        var safePage = Math.Max(1, page);
        var total = await query.CountAsync(cancellationToken);

        var events = await query
            .OrderByDescending(e => e.OccurredAtUtc)
            .ThenByDescending(e => e.EventId)
            .Skip((safePage - 1) * safeSize)
            .Take(safeSize)
            .ToListAsync(cancellationToken);

        var eventIds = events.Select(e => e.EventId).ToList();
        var reportedEventIds = eventIds.Count == 0
            ? new HashSet<long>()
            : (await _db.SecurityIncidents.AsNoTracking()
                .Where(i => i.EmployeeId == userId && i.RelatedAuditEventId != null && eventIds.Contains(i.RelatedAuditEventId.Value))
                .Select(i => i.RelatedAuditEventId!.Value)
                .ToListAsync(cancellationToken))
                .ToHashSet();

        var items = events.Select(e => Map(e, reportedEventIds.Contains(e.EventId))).ToList();
        return new LoginActivityPage
        {
            Items = items,
            Total = total,
            Page = safePage,
            PageSize = safeSize
        };
    }

    public async Task<IReadOnlyList<LoginActivityItem>> GetRecentForEmployeeAsync(
        string userId,
        int take = 8,
        CancellationToken cancellationToken = default)
    {
        var loginTypes = EventTypes.LoginActivityTypes;
        var events = await _db.AuthenticationAuditLogs.AsNoTracking()
            .Where(e => e.TargetUserId == userId && loginTypes.Contains(e.EventType))
            .OrderByDescending(e => e.OccurredAtUtc)
            .ThenByDescending(e => e.EventId)
            .Take(Math.Clamp(take, 1, 25))
            .ToListAsync(cancellationToken);

        return events.Select(e => Map(e, false)).ToList();
    }

    public async Task<LoginActivityItem?> FindOwnEventAsync(
        string userId,
        long eventId,
        CancellationToken cancellationToken = default)
    {
        var loginTypes = EventTypes.LoginActivityTypes;
        var entry = await _db.AuthenticationAuditLogs.AsNoTracking()
            .SingleOrDefaultAsync(e =>
                e.EventId == eventId
                && e.TargetUserId == userId
                && loginTypes.Contains(e.EventType),
                cancellationToken);

        return entry is null ? null : Map(entry, false);
    }

    private static LoginActivityItem Map(AuthenticationAuditLog entry, bool hasIncidentReport)
    {
        var ua = UserAgentParser.Parse(entry.UserAgent);
        var isSuccess = entry.Outcome == Outcomes.Success;
        return new LoginActivityItem
        {
            EventId = entry.EventId,
            OccurredAtUtc = entry.OccurredAtUtc,
            EventType = entry.EventType,
            ActionLabel = EventTypes.Label(entry.EventType),
            Status = isSuccess ? "Successful" : "Failed",
            Outcome = entry.Outcome,
            Severity = entry.Severity,
            IpAddress = string.IsNullOrWhiteSpace(entry.IpAddress) ? "Unknown IP" : entry.IpAddress,
            DeviceName = ua.DeviceName,
            BrowserName = ua.BrowserName,
            Details = entry.Details ?? EventTypes.Label(entry.EventType),
            HasIncidentReport = hasIncidentReport
        };
    }
}

