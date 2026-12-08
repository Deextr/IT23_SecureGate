using Microsoft.EntityFrameworkCore;
using SecureGate1.Data;
using SecureGate1.Models;

namespace SecureGate1.Services;

public sealed class NotificationPage
{
    public IReadOnlyList<SecurityNotification> Items { get; init; } = [];
    public int Total { get; init; }
    public int UnreadCount { get; init; }
    public int Page { get; init; }
    public int PageSize { get; init; }
    public int TotalPages => Math.Max(1, (int)Math.Ceiling(Total / (double)PageSize));
}

public class NotificationService
{
    private readonly IDbContextFactory<ApplicationDbContext> _factory;
    private readonly TimeProvider _time;

    public NotificationService(IDbContextFactory<ApplicationDbContext> factory, TimeProvider time)
    {
        _factory = factory;
        _time = time;
    }

    public async Task NotifyUserAsync(
        string userId,
        string title,
        string message,
        string category,
        string severity = Severities.Info,
        string? linkUrl = null,
        long? incidentId = null,
        long? auditEventId = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
            return;

        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        db.SecurityNotifications.Add(new SecurityNotification
        {
            UserId = userId,
            Title = Truncate(title, 200),
            Message = Truncate(message, 1000),
            Category = Truncate(category, 40),
            Severity = Truncate(severity, 20),
            LinkUrl = string.IsNullOrWhiteSpace(linkUrl) ? null : Truncate(linkUrl, 300),
            RelatedIncidentId = incidentId,
            RelatedAuditEventId = auditEventId,
            IsRead = false,
            CreatedAtUtc = _time.GetUtcNow().UtcDateTime
        });
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task NotifyRolesAsync(
        IEnumerable<string> roleNames,
        string title,
        string message,
        string category,
        string severity = Severities.Info,
        string? linkUrl = null,
        long? incidentId = null,
        long? auditEventId = null,
        string? excludeUserId = null,
        CancellationToken cancellationToken = default)
    {
        var roles = roleNames.Where(r => !string.IsNullOrWhiteSpace(r)).Distinct(StringComparer.Ordinal).ToList();
        if (roles.Count == 0)
            return;

        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        var recipientIds = await (
            from user in db.Users.AsNoTracking()
            join userRole in db.UserRoles.AsNoTracking() on user.Id equals userRole.UserId
            join role in db.Roles.AsNoTracking() on userRole.RoleId equals role.Id
            where user.IsActive && role.Name != null && roles.Contains(role.Name)
            select user.Id)
            .Distinct()
            .ToListAsync(cancellationToken);

        var now = _time.GetUtcNow().UtcDateTime;
        foreach (var recipientId in recipientIds)
        {
            if (!string.IsNullOrEmpty(excludeUserId) && recipientId == excludeUserId)
                continue;

            db.SecurityNotifications.Add(new SecurityNotification
            {
                UserId = recipientId,
                Title = Truncate(title, 200),
                Message = Truncate(message, 1000),
                Category = Truncate(category, 40),
                Severity = Truncate(severity, 20),
                LinkUrl = string.IsNullOrWhiteSpace(linkUrl) ? null : Truncate(linkUrl, 300),
                RelatedIncidentId = incidentId,
                RelatedAuditEventId = auditEventId,
                IsRead = false,
                CreatedAtUtc = now
            });
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<int> GetUnreadCountAsync(string userId, CancellationToken cancellationToken = default)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        return await db.SecurityNotifications.AsNoTracking()
            .CountAsync(n => n.UserId == userId && !n.IsRead, cancellationToken);
    }

    public async Task<IReadOnlyList<SecurityNotification>> GetRecentAsync(
        string userId,
        int take = 6,
        CancellationToken cancellationToken = default)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        return await db.SecurityNotifications.AsNoTracking()
            .Where(n => n.UserId == userId)
            .OrderBy(n => n.IsRead)
            .ThenByDescending(n => n.CreatedAtUtc)
            .Take(Math.Clamp(take, 1, 25))
            .ToListAsync(cancellationToken);
    }

    public async Task<NotificationPage> SearchAsync(
        string userId,
        bool unreadOnly,
        string? category,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        var query = db.SecurityNotifications.AsNoTracking()
            .Where(n => n.UserId == userId);

        if (unreadOnly)
            query = query.Where(n => !n.IsRead);

        if (!string.IsNullOrWhiteSpace(category))
            query = query.Where(n => n.Category == category);

        var total = await query.CountAsync(cancellationToken);
        var unreadCount = await db.SecurityNotifications.AsNoTracking()
            .CountAsync(n => n.UserId == userId && !n.IsRead, cancellationToken);
        var safePage = Math.Max(1, page);
        var safeSize = Math.Clamp(pageSize, 1, 100);

        var items = await query
            .OrderBy(n => n.IsRead)
            .ThenByDescending(n => n.CreatedAtUtc)
            .ThenByDescending(n => n.NotificationId)
            .Skip((safePage - 1) * safeSize)
            .Take(safeSize)
            .ToListAsync(cancellationToken);

        return new NotificationPage
        {
            Items = items,
            Total = total,
            UnreadCount = unreadCount,
            Page = safePage,
            PageSize = safeSize
        };
    }

    public async Task<bool> MarkAsReadAsync(string userId, long notificationId, CancellationToken cancellationToken = default)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        var notification = await db.SecurityNotifications
            .SingleOrDefaultAsync(n => n.NotificationId == notificationId && n.UserId == userId, cancellationToken);
        if (notification is null)
            return false;

        if (!notification.IsRead)
        {
            notification.IsRead = true;
            notification.ReadAtUtc = _time.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(cancellationToken);
        }

        return true;
    }

    public async Task<int> MarkAllAsReadAsync(string userId, CancellationToken cancellationToken = default)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        var now = _time.GetUtcNow().UtcDateTime;
        return await db.SecurityNotifications
            .Where(n => n.UserId == userId && !n.IsRead)
            .ExecuteUpdateAsync(s => s
                .SetProperty(n => n.IsRead, true)
                .SetProperty(n => n.ReadAtUtc, now),
                cancellationToken);
    }

    private static string Truncate(string value, int max) =>
        value.Length <= max ? value : value[..max];
}

