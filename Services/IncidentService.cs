using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using SecureGate1.Data;
using SecureGate1.Models;
using SecureGate1.Security;

namespace SecureGate1.Services;

public sealed class IncidentQuery
{
    public string? Search { get; init; }
    public string? Status { get; init; }
    public string? Category { get; init; }
    public bool EscalatedOnly { get; init; }
    public DateTime? FromUtc { get; init; }
    public DateTime? ToUtcExclusive { get; init; }
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 10;
}

public sealed class IncidentListItem
{
    public SecurityIncident Incident { get; init; } = null!;
    public string EmployeeName { get; init; } = "";
    public string EmployeeEmail { get; init; } = "";
    public string? AssignedOfficerName { get; init; }
    public string? RelatedIpAddress { get; init; }
    public string? RelatedEventLabel { get; init; }
}

public sealed class IncidentPage
{
    public IReadOnlyList<IncidentListItem> Items { get; init; } = [];
    public int Total { get; init; }
    public int Page { get; init; }
    public int PageSize { get; init; }
    public int TotalPages => Math.Max(1, (int)Math.Ceiling(Total / (double)PageSize));
}

public sealed class IncidentMonitoringDetail
{
    public SecurityIncident Incident { get; init; } = null!;
    public ApplicationUser Employee { get; init; } = null!;
    public string EmployeeRole { get; init; } = "";
    public bool EmployeeMfaEnrolled { get; init; }
    public int EmployeeActiveSessions { get; init; }
    public string? AssignedOfficerName { get; init; }
    public AuthenticationAuditLog? RelatedAuditEvent { get; init; }
    public ParsedUserAgent? RelatedDevice { get; init; }
    public IReadOnlyList<LoginActivityItem> RecentLoginAttempts { get; init; } = [];
    public IReadOnlyList<AuthenticationAuditLog> RecentAuditLogs { get; init; } = [];
    public IReadOnlyList<SecurityAlert> RelatedAlerts { get; init; } = [];
    public IReadOnlyList<SecurityIncidentHistory> History { get; init; } = [];
}

public class IncidentService
{
    private readonly IDbContextFactory<ApplicationDbContext> _factory;
    private readonly UserManager<ApplicationUser> _users;
    private readonly AuditService _audit;
    private readonly NotificationService _notifications;
    private readonly SessionService _sessions;
    private readonly UserAdministrationService _userAdmin;
    private readonly MfaService _mfa;
    private readonly TimeProvider _time;

    public IncidentService(
        IDbContextFactory<ApplicationDbContext> factory,
        UserManager<ApplicationUser> users,
        AuditService audit,
        NotificationService notifications,
        SessionService sessions,
        UserAdministrationService userAdmin,
        MfaService mfa,
        TimeProvider time)
    {
        _factory = factory;
        _users = users;
        _audit = audit;
        _notifications = notifications;
        _sessions = sessions;
        _userAdmin = userAdmin;
        _mfa = mfa;
        _time = time;
    }

    public async Task<(ServiceResult Result, long? IncidentId, string? IncidentCode)> CreateReportAsync(
        string employeeId,
        string category,
        string description,
        long? relatedAuditEventId,
        DateTime? activityOccurredAtUtc,
        CancellationToken cancellationToken = default)
    {
        var employee = await _users.FindByIdAsync(employeeId);
        if (employee is not { IsActive: true } || !await _users.IsInRoleAsync(employee, Roles.Employee))
            return (ServiceResult.Fail("Only active employees can submit suspicious activity reports."), null, null);

        if (!IncidentCategories.ValidSet.Contains(category))
            return (ServiceResult.Fail("Select a valid incident category."), null, null);

        var cleanDescription = AuditService.CleanMultiline(description, 2000) ?? "";
        if (cleanDescription.Length < 10)
            return (ServiceResult.Fail("Provide a description of at least 10 characters explaining the suspicious activity."), null, null);

        var now = _time.GetUtcNow().UtcDateTime;
        await using var db = await _factory.CreateDbContextAsync(cancellationToken);

        AuthenticationAuditLog? relatedEvent = null;
        if (relatedAuditEventId.HasValue)
        {
            relatedEvent = await db.AuthenticationAuditLogs.AsNoTracking()
                .SingleOrDefaultAsync(e =>
                    e.EventId == relatedAuditEventId.Value
                    && e.TargetUserId == employeeId
                    && EventTypes.LoginActivityTypes.Contains(e.EventType),
                    cancellationToken);

            if (relatedEvent is null)
                return (ServiceResult.Fail("The selected login activity record was not found for your account."), null, null);

            var duplicateForEvent = await db.SecurityIncidents.AsNoTracking()
                .FirstOrDefaultAsync(i =>
                    i.EmployeeId == employeeId
                    && i.RelatedAuditEventId == relatedAuditEventId.Value
                    && !IncidentStatuses.TerminalStatuses.Contains(i.Status),
                    cancellationToken);

            if (duplicateForEvent is not null)
            {
                return (ServiceResult.Fail($"An open incident ({duplicateForEvent.IncidentCode}) already exists for this login event."),
                    duplicateForEvent.IncidentId,
                    duplicateForEvent.IncidentCode);
            }
        }
        else
        {
            var recentThreshold = now.AddMinutes(-5);
            var recentDuplicate = await db.SecurityIncidents.AsNoTracking()
                .FirstOrDefaultAsync(i =>
                    i.EmployeeId == employeeId
                    && i.Category == category
                    && i.Description == cleanDescription
                    && i.Status == IncidentStatuses.PendingInvestigation
                    && i.CreatedAtUtc >= recentThreshold,
                    cancellationToken);

            if (recentDuplicate is not null)
            {
                return (ServiceResult.Fail($"A matching report ({recentDuplicate.IncidentCode}) was already submitted a moment ago."),
                    recentDuplicate.IncidentId,
                    recentDuplicate.IncidentCode);
            }
        }

        var incidentCode = GenerateIncidentCode(now);
        var effectiveActivityTime = activityOccurredAtUtc ?? relatedEvent?.OccurredAtUtc;
        var alertSeverity = category == IncidentCategories.UnauthorizedAccountAccess
            ? Severities.High
            : Severities.Medium;

        var alert = new SecurityAlert
        {
            RuleKey = $"incident-{incidentCode}",
            Title = $"Employee report {incidentCode}: {IncidentCategories.Label(category)}",
            Severity = alertSeverity,
            Status = AlertStatuses.Open,
            RelatedEventId = relatedEvent?.EventId,
            TargetUserId = employeeId,
            SourceIp = relatedEvent?.IpAddress,
            CreatedAtUtc = now
        };
        db.SecurityAlerts.Add(alert);
        await db.SaveChangesAsync(cancellationToken);

        var incident = new SecurityIncident
        {
            IncidentCode = incidentCode,
            EmployeeId = employeeId,
            RelatedAuditEventId = relatedEvent?.EventId,
            LinkedAlertId = alert.AlertId,
            Category = category,
            Description = cleanDescription,
            ActivityOccurredAtUtc = effectiveActivityTime,
            Status = IncidentStatuses.PendingInvestigation,
            ResponsibleRole = "Security Officer",
            AssessmentOutcome = IncidentAssessments.None,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            LastUpdatedById = employeeId
        };
        db.SecurityIncidents.Add(incident);
        await db.SaveChangesAsync(cancellationToken);

        db.SecurityIncidentHistories.Add(new SecurityIncidentHistory
        {
            IncidentId = incident.IncidentId,
            PreviousStatus = null,
            NewStatus = IncidentStatuses.PendingInvestigation,
            ActionName = "Incident Reported",
            ChangedByUserId = employeeId,
            ChangedByRole = Roles.DisplayName(Roles.Employee),
            Notes = cleanDescription,
            OccurredAtUtc = now
        });
        await db.SaveChangesAsync(cancellationToken);

        await _audit.WriteAsync(new AuditWrite
        {
            EventType = EventTypes.IncidentReported,
            Outcome = Outcomes.Success,
            Severity = alertSeverity,
            ActorUserId = employeeId,
            TargetUserId = employeeId,
            SubjectIdentifier = employee.Email ?? employeeId,
            Details = $"Incident={incident.IncidentCode}; Category={category}" +
                      (relatedEvent is not null ? $"; RelatedEvent={relatedEvent.EventId}" : "")
        }, cancellationToken);

        await _notifications.NotifyRolesAsync(
            [Roles.SecurityOfficer],
            $"New security incident {incident.IncidentCode}",
            $"{employee.DisplayName} reported {IncidentCategories.Label(category)}. Pending investigation.",
            NotificationCategories.IncidentSubmitted,
            alertSeverity,
            $"/Monitoring/Incidents/Details?id={incident.IncidentId}",
            incident.IncidentId,
            relatedEvent?.EventId,
            excludeUserId: employeeId,
            cancellationToken);

        await _notifications.NotifyUserAsync(
            employeeId,
            $"Incident report {incident.IncidentCode} received",
            $"Your report ({IncidentCategories.Label(category)}) has been submitted for Security Officer review.",
            NotificationCategories.IncidentSubmitted,
            Severities.Info,
            $"/Employee/Incidents/Details?id={incident.IncidentId}",
            incident.IncidentId,
            relatedEvent?.EventId,
            cancellationToken);

        return (ServiceResult.Ok($"Security incident {incident.IncidentCode} has been submitted for investigation."), incident.IncidentId, incident.IncidentCode);
    }

    public async Task<IncidentPage> ListForEmployeeAsync(
        string employeeId,
        string? status,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        var query = db.SecurityIncidents.AsNoTracking()
            .Where(i => i.EmployeeId == employeeId);

        if (!string.IsNullOrWhiteSpace(status) && IncidentStatuses.ValidSet.Contains(status))
            query = query.Where(i => i.Status == status);

        var safePage = Math.Max(1, page);
        var safeSize = Math.Clamp(pageSize, 1, 100);
        var total = await query.CountAsync(cancellationToken);

        var rows = await query
            .OrderByDescending(i => i.UpdatedAtUtc)
            .ThenByDescending(i => i.IncidentId)
            .Skip((safePage - 1) * safeSize)
            .Take(safeSize)
            .Include(i => i.RelatedAuditEvent)
            .Include(i => i.AssignedOfficer)
            .ToListAsync(cancellationToken);

        var items = rows.Select(i => new IncidentListItem
        {
            Incident = i,
            AssignedOfficerName = i.AssignedOfficer?.DisplayName,
            RelatedIpAddress = i.RelatedAuditEvent?.IpAddress,
            RelatedEventLabel = i.RelatedAuditEvent is null ? null : EventTypes.Label(i.RelatedAuditEvent.EventType)
        }).ToList();

        return new IncidentPage { Items = items, Total = total, Page = safePage, PageSize = safeSize };
    }

    public async Task<SecurityIncident?> GetDetailForEmployeeAsync(
        string employeeId,
        long incidentId,
        CancellationToken cancellationToken = default)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        return await db.SecurityIncidents.AsNoTracking()
            .Include(i => i.RelatedAuditEvent)
            .Include(i => i.AssignedOfficer)
            .Include(i => i.History.OrderByDescending(h => h.OccurredAtUtc))
                .ThenInclude(h => h.ChangedByUser)
            .SingleOrDefaultAsync(i => i.IncidentId == incidentId && i.EmployeeId == employeeId, cancellationToken);
    }

    public async Task<int> CountOpenForEmployeeAsync(string employeeId, CancellationToken cancellationToken = default)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        return await db.SecurityIncidents.AsNoTracking()
            .CountAsync(i => i.EmployeeId == employeeId && !IncidentStatuses.TerminalStatuses.Contains(i.Status), cancellationToken);
    }

    public async Task<IncidentPage> SearchForMonitoringAsync(
        IncidentQuery input,
        CancellationToken cancellationToken = default)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        var query = db.SecurityIncidents.AsNoTracking()
            .Include(i => i.Employee)
            .Include(i => i.AssignedOfficer)
            .Include(i => i.RelatedAuditEvent)
            .AsQueryable();

        if (input.EscalatedOnly)
            query = query.Where(i => i.Status == IncidentStatuses.Escalated);
        else if (!string.IsNullOrWhiteSpace(input.Status) && IncidentStatuses.ValidSet.Contains(input.Status))
            query = query.Where(i => i.Status == input.Status);

        if (!string.IsNullOrWhiteSpace(input.Category) && IncidentCategories.ValidSet.Contains(input.Category))
            query = query.Where(i => i.Category == input.Category);

        if (input.FromUtc.HasValue)
            query = query.Where(i => i.CreatedAtUtc >= input.FromUtc.Value);
        if (input.ToUtcExclusive.HasValue)
            query = query.Where(i => i.CreatedAtUtc < input.ToUtcExclusive.Value);

        if (!string.IsNullOrWhiteSpace(input.Search))
        {
            var term = input.Search.Trim();
            if (term.Length > 100)
                term = term[..100];
            query = query.Where(i =>
                i.IncidentCode.Contains(term)
                || i.Description.Contains(term)
                || i.Employee.DisplayName.Contains(term)
                || (i.Employee.Email != null && i.Employee.Email.Contains(term)));
        }

        var safePage = Math.Max(1, input.Page);
        var safeSize = Math.Clamp(input.PageSize, 1, 100);
        var total = await query.CountAsync(cancellationToken);

        var rows = await query
            .OrderByDescending(i => i.Status == IncidentStatuses.Escalated)
            .ThenByDescending(i => i.Status == IncidentStatuses.PendingInvestigation)
            .ThenByDescending(i => i.UpdatedAtUtc)
            .Skip((safePage - 1) * safeSize)
            .Take(safeSize)
            .ToListAsync(cancellationToken);

        var items = rows.Select(i => new IncidentListItem
        {
            Incident = i,
            EmployeeName = i.Employee.DisplayName,
            EmployeeEmail = i.Employee.Email ?? "",
            AssignedOfficerName = i.AssignedOfficer?.DisplayName,
            RelatedIpAddress = i.RelatedAuditEvent?.IpAddress,
            RelatedEventLabel = i.RelatedAuditEvent is null ? null : EventTypes.Label(i.RelatedAuditEvent.EventType)
        }).ToList();

        return new IncidentPage { Items = items, Total = total, Page = safePage, PageSize = safeSize };
    }

    public async Task<IncidentMonitoringDetail?> GetDetailForMonitoringAsync(
        long incidentId,
        CancellationToken cancellationToken = default)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        var incident = await db.SecurityIncidents.AsNoTracking()
            .Include(i => i.Employee)
            .Include(i => i.AssignedOfficer)
            .Include(i => i.RelatedAuditEvent)
            .Include(i => i.LinkedAlert)
            .Include(i => i.History.OrderByDescending(h => h.OccurredAtUtc))
                .ThenInclude(h => h.ChangedByUser)
            .SingleOrDefaultAsync(i => i.IncidentId == incidentId, cancellationToken);

        if (incident is null)
            return null;

        var roles = await _users.GetRolesAsync(incident.Employee);
        var roleLabel = string.Join(", ", roles.Select(Roles.DisplayName));
        var mfaEnrolled = await _mfa.IsEnrolledAsync(incident.EmployeeId, cancellationToken);
        var activeSessions = await _sessions.CountActiveAsync(incident.EmployeeId, cancellationToken);

        var loginTypes = EventTypes.LoginActivityTypes;
        var recentLogins = await db.AuthenticationAuditLogs.AsNoTracking()
            .Where(e => e.TargetUserId == incident.EmployeeId && loginTypes.Contains(e.EventType))
            .OrderByDescending(e => e.OccurredAtUtc)
            .Take(10)
            .ToListAsync(cancellationToken);

        var recentAudit = await db.AuthenticationAuditLogs.AsNoTracking()
            .Where(e => e.ActorUserId == incident.EmployeeId || e.TargetUserId == incident.EmployeeId)
            .OrderByDescending(e => e.OccurredAtUtc)
            .Take(15)
            .ToListAsync(cancellationToken);

        var alerts = await db.SecurityAlerts.AsNoTracking()
            .Where(a => a.TargetUserId == incident.EmployeeId)
            .OrderByDescending(a => a.CreatedAtUtc)
            .Take(8)
            .ToListAsync(cancellationToken);

        return new IncidentMonitoringDetail
        {
            Incident = incident,
            Employee = incident.Employee,
            EmployeeRole = string.IsNullOrWhiteSpace(roleLabel) ? Roles.DisplayName(Roles.Employee) : roleLabel,
            EmployeeMfaEnrolled = mfaEnrolled,
            EmployeeActiveSessions = activeSessions,
            AssignedOfficerName = incident.AssignedOfficer?.DisplayName,
            RelatedAuditEvent = incident.RelatedAuditEvent,
            RelatedDevice = incident.RelatedAuditEvent is null ? null : UserAgentParser.Parse(incident.RelatedAuditEvent.UserAgent),
            RecentLoginAttempts = recentLogins.Select(e =>
            {
                var ua = UserAgentParser.Parse(e.UserAgent);
                return new LoginActivityItem
                {
                    EventId = e.EventId,
                    OccurredAtUtc = e.OccurredAtUtc,
                    EventType = e.EventType,
                    ActionLabel = EventTypes.Label(e.EventType),
                    Status = e.Outcome == Outcomes.Success ? "Successful" : "Failed",
                    Outcome = e.Outcome,
                    Severity = e.Severity,
                    IpAddress = e.IpAddress ?? "Unknown IP",
                    DeviceName = ua.DeviceName,
                    BrowserName = ua.BrowserName,
                    Details = e.Details ?? EventTypes.Label(e.EventType)
                };
            }).ToList(),
            RecentAuditLogs = recentAudit,
            RelatedAlerts = alerts,
            History = incident.History.OrderByDescending(h => h.OccurredAtUtc).ToList()
        };
    }

    public async Task<ServiceResult> StartInvestigationAsync(
        long incidentId,
        string officerId,
        string? investigationNotes,
        CancellationToken cancellationToken = default)
    {
        if (!await IsActiveRoleAsync(officerId, Roles.SecurityOfficer))
            return ServiceResult.Fail("Only an active Security Officer can start an investigation.");

        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        var incident = await db.SecurityIncidents.SingleOrDefaultAsync(i => i.IncidentId == incidentId, cancellationToken);
        if (incident is null)
            return ServiceResult.Fail("Incident was not found.");
        if (incident.Status != IncidentStatuses.PendingInvestigation)
            return ServiceResult.Fail("Only incidents in Pending Investigation status can be started.");

        var now = _time.GetUtcNow().UtcDateTime;
        var prevStatus = incident.Status;
        var cleanNotes = AuditService.CleanMultiline(investigationNotes, 2000);

        incident.Status = IncidentStatuses.UnderInvestigation;
        incident.AssignedOfficerId = officerId;
        incident.ResponsibleRole = "Security Officer";
        if (!string.IsNullOrWhiteSpace(cleanNotes))
            incident.InvestigationNotes = cleanNotes;
        incident.UpdatedAtUtc = now;
        incident.LastUpdatedById = officerId;

        await SyncLinkedAlertAsync(db, incident, AlertStatuses.Acknowledged, InvestigationStatuses.InProgress, officerId, cleanNotes ?? "Investigation started.", now, cancellationToken);

        db.SecurityIncidentHistories.Add(new SecurityIncidentHistory
        {
            IncidentId = incident.IncidentId,
            PreviousStatus = prevStatus,
            NewStatus = IncidentStatuses.UnderInvestigation,
            ActionName = "Started Investigation",
            ChangedByUserId = officerId,
            ChangedByRole = Roles.DisplayName(Roles.SecurityOfficer),
            Notes = cleanNotes ?? "Security Officer began reviewing the incident.",
            OccurredAtUtc = now
        });

        await db.SaveChangesAsync(cancellationToken);

        await _audit.WriteAsync(new AuditWrite
        {
            EventType = EventTypes.IncidentUpdated,
            Outcome = Outcomes.Success,
            ActorUserId = officerId,
            TargetUserId = incident.EmployeeId,
            Details = $"Incident={incident.IncidentCode}; Status={IncidentStatuses.UnderInvestigation}"
        }, cancellationToken);

        await _notifications.NotifyUserAsync(
            incident.EmployeeId,
            $"Incident {incident.IncidentCode} is under investigation",
            "A Security Officer has started investigating your suspicious activity report.",
            NotificationCategories.IncidentUpdated,
            Severities.Info,
            $"/Employee/Incidents/Details?id={incident.IncidentId}",
            incident.IncidentId,
            cancellationToken: cancellationToken);

        return ServiceResult.Ok($"Investigation started for {incident.IncidentCode}.");
    }

    public async Task<ServiceResult> MarkFalseAlarmAsync(
        long incidentId,
        string officerId,
        string investigationNotes,
        string resolutionRemarks,
        CancellationToken cancellationToken = default)
    {
        if (!await IsActiveMonitoringOfficerAsync(officerId))
            return ServiceResult.Fail("You are not authorized to update this incident.");

        var cleanNotes = AuditService.CleanMultiline(investigationNotes, 2000) ?? "";
        var cleanRemarks = AuditService.CleanMultiline(resolutionRemarks, 2000) ?? "";
        if (cleanNotes.Length < 5 || cleanRemarks.Length < 5)
            return ServiceResult.Fail("Provide investigation notes and resolution remarks before closing as a false alarm.");

        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        var incident = await db.SecurityIncidents.SingleOrDefaultAsync(i => i.IncidentId == incidentId, cancellationToken);
        if (incident is null)
            return ServiceResult.Fail("Incident was not found.");
        if (incident.Status is not (IncidentStatuses.PendingInvestigation or IncidentStatuses.UnderInvestigation or IncidentStatuses.ActionRequired))
            return ServiceResult.Fail("This incident cannot be marked as a false alarm from its current status.");

        var now = _time.GetUtcNow().UtcDateTime;
        var prevStatus = incident.Status;

        incident.Status = IncidentStatuses.ClosedFalseAlarm;
        incident.AssessmentOutcome = IncidentAssessments.FalseAlarm;
        incident.AssignedOfficerId ??= officerId;
        incident.ResponsibleRole = "Closed";
        incident.InvestigationNotes = cleanNotes;
        incident.ResolutionRemarks = cleanRemarks;
        incident.ResolvedAtUtc = now;
        incident.UpdatedAtUtc = now;
        incident.LastUpdatedById = officerId;

        await SyncLinkedAlertAsync(db, incident, AlertStatuses.Resolved, InvestigationStatuses.Closed, officerId, cleanRemarks, now, cancellationToken);

        db.SecurityIncidentHistories.Add(new SecurityIncidentHistory
        {
            IncidentId = incident.IncidentId,
            PreviousStatus = prevStatus,
            NewStatus = IncidentStatuses.ClosedFalseAlarm,
            ActionName = "Marked as False Alarm",
            ChangedByUserId = officerId,
            ChangedByRole = await GetActorRoleLabelAsync(officerId),
            Notes = $"Notes: {cleanNotes}\nResolution: {cleanRemarks}",
            OccurredAtUtc = now
        });

        await db.SaveChangesAsync(cancellationToken);

        await _audit.WriteAsync(new AuditWrite
        {
            EventType = EventTypes.IncidentClosedFalseAlarm,
            Outcome = Outcomes.Success,
            ActorUserId = officerId,
            TargetUserId = incident.EmployeeId,
            Details = $"Incident={incident.IncidentCode}; Assessment=FalseAlarm"
        }, cancellationToken);

        await _notifications.NotifyUserAsync(
            incident.EmployeeId,
            $"Incident {incident.IncidentCode} closed (False Alarm)",
            $"Investigation concluded that no unauthorized security incident occurred. Remarks: {cleanRemarks}",
            NotificationCategories.IncidentResolved,
            Severities.Info,
            $"/Employee/Incidents/Details?id={incident.IncidentId}",
            incident.IncidentId,
            cancellationToken: cancellationToken);

        return ServiceResult.Ok($"Incident {incident.IncidentCode} marked as False Alarm and closed.");
    }

    public async Task<ServiceResult> ClassifySuspiciousRequiresActionAsync(
        long incidentId,
        string officerId,
        string investigationNotes,
        string requiredEmployeeAction,
        CancellationToken cancellationToken = default)
    {
        if (!await IsActiveMonitoringOfficerAsync(officerId))
            return ServiceResult.Fail("You are not authorized to classify this incident.");

        var cleanNotes = AuditService.CleanMultiline(investigationNotes, 2000) ?? "";
        var cleanAction = AuditService.Clean(requiredEmployeeAction, 500) ?? "";
        if (cleanNotes.Length < 5 || cleanAction.Length < 5)
            return ServiceResult.Fail("Provide investigation notes and required security action guidance.");

        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        var incident = await db.SecurityIncidents.SingleOrDefaultAsync(i => i.IncidentId == incidentId, cancellationToken);
        if (incident is null)
            return ServiceResult.Fail("Incident was not found.");
        if (incident.Status is not (IncidentStatuses.PendingInvestigation or IncidentStatuses.UnderInvestigation))
            return ServiceResult.Fail("Only pending or active investigations can be classified as Action Required.");

        var now = _time.GetUtcNow().UtcDateTime;
        var prevStatus = incident.Status;

        incident.Status = IncidentStatuses.ActionRequired;
        incident.AssessmentOutcome = IncidentAssessments.SuspiciousRequiresAction;
        incident.AssignedOfficerId ??= officerId;
        incident.ResponsibleRole = "Employee / Security Officer";
        incident.InvestigationNotes = cleanNotes;
        incident.RequiredEmployeeAction = cleanAction;
        incident.UpdatedAtUtc = now;
        incident.LastUpdatedById = officerId;

        await SyncLinkedAlertAsync(db, incident, AlertStatuses.Acknowledged, InvestigationStatuses.InProgress, officerId, cleanNotes, now, cancellationToken);

        db.SecurityIncidentHistories.Add(new SecurityIncidentHistory
        {
            IncidentId = incident.IncidentId,
            PreviousStatus = prevStatus,
            NewStatus = IncidentStatuses.ActionRequired,
            ActionName = "Classified as Suspicious / Requires Action",
            ChangedByUserId = officerId,
            ChangedByRole = await GetActorRoleLabelAsync(officerId),
            Notes = $"Notes: {cleanNotes}\nRequired Action: {cleanAction}",
            OccurredAtUtc = now
        });

        await db.SaveChangesAsync(cancellationToken);

        await _audit.WriteAsync(new AuditWrite
        {
            EventType = EventTypes.IncidentUpdated,
            Outcome = Outcomes.Success,
            Severity = Severities.Medium,
            ActorUserId = officerId,
            TargetUserId = incident.EmployeeId,
            Details = $"Incident={incident.IncidentCode}; Status={IncidentStatuses.ActionRequired}; Assessment=SuspiciousRequiresAction"
        }, cancellationToken);

        await _notifications.NotifyUserAsync(
            incident.EmployeeId,
            $"Action required for incident {incident.IncidentCode}",
            $"Security review flagged suspicious activity. Required action: {cleanAction}",
            NotificationCategories.ActionRequired,
            Severities.High,
            $"/Employee/Incidents/Details?id={incident.IncidentId}",
            incident.IncidentId,
            cancellationToken: cancellationToken);

        return ServiceResult.Ok($"Incident {incident.IncidentCode} updated to Action Required.");
    }

    public async Task<ServiceResult> ConfirmUnauthorizedAccessAsync(
        long incidentId,
        string officerId,
        string investigationNotes,
        string? requiredEmployeeAction,
        bool escalateImmediately,
        CancellationToken cancellationToken = default)
    {
        if (!await IsActiveRoleAsync(officerId, Roles.SecurityOfficer))
            return ServiceResult.Fail("Only an active Security Officer can confirm unauthorized access.");

        var cleanNotes = AuditService.CleanMultiline(investigationNotes, 2000) ?? "";
        if (cleanNotes.Length < 5)
            return ServiceResult.Fail("Provide investigation notes documenting the confirmed unauthorized access.");

        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        var incident = await db.SecurityIncidents.SingleOrDefaultAsync(i => i.IncidentId == incidentId, cancellationToken);
        if (incident is null)
            return ServiceResult.Fail("Incident was not found.");
        if (IncidentStatuses.TerminalSet.Contains(incident.Status))
            return ServiceResult.Fail("Closed incidents cannot be modified.");

        var employee = await _users.FindByIdAsync(incident.EmployeeId);
        if (employee is null)
            return ServiceResult.Fail("Associated employee account was not found.");

        var now = _time.GetUtcNow().UtcDateTime;
        var prevStatus = incident.Status;

        // Automated protection response: revoke all active sessions & rotate security stamp
        var revokedCount = await _sessions.RevokeAllForUserAsync(
            employee.Id,
            officerId,
            $"Revoked due to confirmed unauthorized access ({incident.IncidentCode})",
            cancellationToken);
        await _users.UpdateSecurityStampAsync(employee);

        var actionGuidance = AuditService.Clean(requiredEmployeeAction, 500);
        if (string.IsNullOrWhiteSpace(actionGuidance))
        {
            actionGuidance = escalateImmediately
                ? "All active sessions have been revoked. Wait for Administrator review or change your password and verify your MFA settings immediately upon sign-in."
                : "All active sessions have been revoked. Sign in again, change your password immediately, and review your authenticator configuration.";
        }

        incident.AssessmentOutcome = IncidentAssessments.ConfirmedUnauthorizedAccess;
        incident.AssignedOfficerId ??= officerId;
        incident.InvestigationNotes = cleanNotes;
        incident.RequiredEmployeeAction = actionGuidance;
        incident.UpdatedAtUtc = now;
        incident.LastUpdatedById = officerId;

        if (escalateImmediately)
        {
            incident.Status = IncidentStatuses.Escalated;
            incident.EscalatedAtUtc = now;
            incident.EscalatedByOfficerId = officerId;
            incident.ResponsibleRole = "Administrator";
        }
        else
        {
            incident.Status = IncidentStatuses.ActionRequired;
            incident.ResponsibleRole = "Employee / Security Officer";
        }

        await SyncLinkedAlertAsync(db, incident, AlertStatuses.Acknowledged, InvestigationStatuses.InProgress, officerId, cleanNotes, now, cancellationToken);

        db.SecurityIncidentHistories.Add(new SecurityIncidentHistory
        {
            IncidentId = incident.IncidentId,
            PreviousStatus = prevStatus,
            NewStatus = incident.Status,
            ActionName = escalateImmediately
                ? "Confirmed Unauthorized Access & Escalated to Administrator"
                : "Confirmed Unauthorized Access",
            ChangedByUserId = officerId,
            ChangedByRole = Roles.DisplayName(Roles.SecurityOfficer),
            Notes = $"Sessions revoked: {revokedCount}. Notes: {cleanNotes}",
            OccurredAtUtc = now
        });

        await db.SaveChangesAsync(cancellationToken);

        await _audit.WriteAsync(new AuditWrite
        {
            EventType = EventTypes.UnauthorizedAccessConfirmed,
            Outcome = Outcomes.Success,
            Severity = Severities.Critical,
            ActorUserId = officerId,
            TargetUserId = employee.Id,
            SubjectIdentifier = employee.Email ?? employee.Id,
            Details = $"Incident={incident.IncidentCode}; RevokedSessions={revokedCount}; Escalated={escalateImmediately}"
        }, cancellationToken);

        if (revokedCount > 0)
        {
            await _audit.WriteAsync(new AuditWrite
            {
                EventType = EventTypes.SessionRevoked,
                Outcome = Outcomes.Success,
                Severity = Severities.High,
                ActorUserId = officerId,
                TargetUserId = employee.Id,
                Details = $"Revoked {revokedCount} active session(s) after unauthorized access confirmation on {incident.IncidentCode}."
            }, cancellationToken);
        }

        await _notifications.NotifyUserAsync(
            employee.Id,
            $"Security alert: Unauthorized access confirmed ({incident.IncidentCode})",
            $"All active sessions have been terminated to protect your account. {actionGuidance}",
            NotificationCategories.ActionRequired,
            Severities.Critical,
            $"/Employee/Incidents/Details?id={incident.IncidentId}",
            incident.IncidentId,
            cancellationToken: cancellationToken);

        if (escalateImmediately)
        {
            await _audit.WriteAsync(new AuditWrite
            {
                EventType = EventTypes.IncidentEscalated,
                Outcome = Outcomes.Success,
                Severity = Severities.High,
                ActorUserId = officerId,
                TargetUserId = employee.Id,
                Details = $"Incident={incident.IncidentCode} escalated to Administrator after confirmed unauthorized access."
            }, cancellationToken);

            await _notifications.NotifyRolesAsync(
                [Roles.Administrator, Roles.Superadmin],
                $"Escalated incident {incident.IncidentCode}: Unauthorized access confirmed",
                $"Security Officer confirmed unauthorized access for {employee.DisplayName}. Active sessions were revoked; Administrator review is required.",
                NotificationCategories.IncidentEscalated,
                Severities.Critical,
                $"/Monitoring/Incidents/Details?id={incident.IncidentId}",
                incident.IncidentId,
                cancellationToken: cancellationToken);
        }

        return ServiceResult.Ok(escalateImmediately
            ? $"Unauthorized access confirmed, {revokedCount} session(s) revoked, and incident escalated to Administrator."
            : $"Unauthorized access confirmed and {revokedCount} active session(s) revoked.");
    }

    public async Task<ServiceResult> EscalateToAdminAsync(
        long incidentId,
        string officerId,
        string investigationNotes,
        CancellationToken cancellationToken = default)
    {
        if (!await IsActiveRoleAsync(officerId, Roles.SecurityOfficer))
            return ServiceResult.Fail("Only a Security Officer can escalate an incident to an Administrator.");

        var cleanNotes = AuditService.CleanMultiline(investigationNotes, 2000) ?? "";
        if (cleanNotes.Length < 5)
            return ServiceResult.Fail("Provide investigation findings before escalating to an Administrator.");

        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        var incident = await db.SecurityIncidents
            .Include(i => i.Employee)
            .SingleOrDefaultAsync(i => i.IncidentId == incidentId, cancellationToken);
        if (incident is null)
            return ServiceResult.Fail("Incident was not found.");
        if (incident.Status is not (IncidentStatuses.PendingInvestigation or IncidentStatuses.UnderInvestigation or IncidentStatuses.ActionRequired))
            return ServiceResult.Fail("This incident cannot be escalated from its current status.");

        var now = _time.GetUtcNow().UtcDateTime;
        var prevStatus = incident.Status;

        incident.Status = IncidentStatuses.Escalated;
        incident.AssignedOfficerId ??= officerId;
        incident.EscalatedByOfficerId = officerId;
        incident.EscalatedAtUtc = now;
        incident.ResponsibleRole = "Administrator";
        incident.InvestigationNotes = cleanNotes;
        incident.UpdatedAtUtc = now;
        incident.LastUpdatedById = officerId;

        await SyncLinkedAlertAsync(db, incident, AlertStatuses.Acknowledged, InvestigationStatuses.InProgress, officerId, cleanNotes, now, cancellationToken);

        db.SecurityIncidentHistories.Add(new SecurityIncidentHistory
        {
            IncidentId = incident.IncidentId,
            PreviousStatus = prevStatus,
            NewStatus = IncidentStatuses.Escalated,
            ActionName = "Escalated to Administrator",
            ChangedByUserId = officerId,
            ChangedByRole = Roles.DisplayName(Roles.SecurityOfficer),
            Notes = cleanNotes,
            OccurredAtUtc = now
        });

        await db.SaveChangesAsync(cancellationToken);

        await _audit.WriteAsync(new AuditWrite
        {
            EventType = EventTypes.IncidentEscalated,
            Outcome = Outcomes.Success,
            Severity = Severities.High,
            ActorUserId = officerId,
            TargetUserId = incident.EmployeeId,
            Details = $"Incident={incident.IncidentCode} escalated to Administrator."
        }, cancellationToken);

        await _notifications.NotifyRolesAsync(
            [Roles.Administrator, Roles.Superadmin],
            $"Escalated incident {incident.IncidentCode}",
            $"Security Officer escalated an incident involving {incident.Employee.DisplayName} for administrative review.",
            NotificationCategories.IncidentEscalated,
            Severities.High,
            $"/Monitoring/Incidents/Details?id={incident.IncidentId}",
            incident.IncidentId,
            cancellationToken: cancellationToken);

        await _notifications.NotifyUserAsync(
            incident.EmployeeId,
            $"Incident {incident.IncidentCode} escalated to Administration",
            "Your security incident has been escalated to an Administrator for further review and account protection.",
            NotificationCategories.IncidentUpdated,
            Severities.Medium,
            $"/Employee/Incidents/Details?id={incident.IncidentId}",
            incident.IncidentId,
            cancellationToken: cancellationToken);

        return ServiceResult.Ok($"Incident {incident.IncidentCode} has been escalated to Administrators.");
    }

    public async Task<ServiceResult> ResolveIncidentAsync(
        long incidentId,
        string actorId,
        string resolutionRemarks,
        string? investigationNotes,
        CancellationToken cancellationToken = default)
    {
        var isAdmin = await IsActiveAdminAsync(actorId);
        var isOfficer = await IsActiveRoleAsync(actorId, Roles.SecurityOfficer);
        if (!isAdmin && !isOfficer)
            return ServiceResult.Fail("You are not authorized to resolve this incident.");

        var cleanRemarks = AuditService.CleanMultiline(resolutionRemarks, 2000) ?? "";
        if (cleanRemarks.Length < 5)
            return ServiceResult.Fail("Resolution remarks are required to resolve an incident.");

        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        var incident = await db.SecurityIncidents.SingleOrDefaultAsync(i => i.IncidentId == incidentId, cancellationToken);
        if (incident is null)
            return ServiceResult.Fail("Incident was not found.");

        if (incident.Status == IncidentStatuses.Escalated && !isAdmin)
            return ServiceResult.Fail("Escalated incidents must be resolved by an Administrator.");

        if (incident.Status is not (IncidentStatuses.UnderInvestigation or IncidentStatuses.ActionRequired or IncidentStatuses.Escalated))
            return ServiceResult.Fail("Start an investigation before resolving this incident.");

        var now = _time.GetUtcNow().UtcDateTime;
        var prevStatus = incident.Status;
        var cleanNotes = AuditService.CleanMultiline(investigationNotes, 2000);

        incident.Status = IncidentStatuses.Resolved;
        incident.ResponsibleRole = "Closed";
        incident.ResolutionRemarks = cleanRemarks;
        if (!string.IsNullOrWhiteSpace(cleanNotes))
            incident.InvestigationNotes = cleanNotes;
        if (isAdmin)
            incident.AdminDecisionNotes = string.IsNullOrWhiteSpace(incident.AdminDecisionNotes) ? cleanRemarks : incident.AdminDecisionNotes;
        incident.ResolvedAtUtc = now;
        incident.UpdatedAtUtc = now;
        incident.LastUpdatedById = actorId;

        await SyncLinkedAlertAsync(db, incident, AlertStatuses.Resolved, InvestigationStatuses.Closed, actorId, cleanRemarks, now, cancellationToken);

        var actorRole = isAdmin ? Roles.DisplayName(Roles.Administrator) : Roles.DisplayName(Roles.SecurityOfficer);
        db.SecurityIncidentHistories.Add(new SecurityIncidentHistory
        {
            IncidentId = incident.IncidentId,
            PreviousStatus = prevStatus,
            NewStatus = IncidentStatuses.Resolved,
            ActionName = "Incident Resolved",
            ChangedByUserId = actorId,
            ChangedByRole = actorRole,
            Notes = cleanRemarks,
            OccurredAtUtc = now
        });

        await db.SaveChangesAsync(cancellationToken);

        await _audit.WriteAsync(new AuditWrite
        {
            EventType = EventTypes.IncidentResolved,
            Outcome = Outcomes.Success,
            ActorUserId = actorId,
            TargetUserId = incident.EmployeeId,
            Details = $"Incident={incident.IncidentCode}; Status={IncidentStatuses.Resolved}"
        }, cancellationToken);

        await _notifications.NotifyUserAsync(
            incident.EmployeeId,
            $"Incident {incident.IncidentCode} resolved",
            $"Your security incident has been resolved. Remarks: {cleanRemarks}",
            NotificationCategories.IncidentResolved,
            Severities.Info,
            $"/Employee/Incidents/Details?id={incident.IncidentId}",
            incident.IncidentId,
            cancellationToken: cancellationToken);

        if (isAdmin && !string.IsNullOrEmpty(incident.AssignedOfficerId) && incident.AssignedOfficerId != actorId)
        {
            await _notifications.NotifyUserAsync(
                incident.AssignedOfficerId,
                $"Escalated incident {incident.IncidentCode} resolved",
                $"Administrator resolved escalated incident {incident.IncidentCode}.",
                NotificationCategories.IncidentResolved,
                Severities.Info,
                $"/Monitoring/Incidents/Details?id={incident.IncidentId}",
                incident.IncidentId,
                cancellationToken: cancellationToken);
        }

        return ServiceResult.Ok($"Incident {incident.IncidentCode} has been resolved.");
    }

    public async Task<ServiceResult> AdminDisableAccountAsync(
        long incidentId,
        string adminId,
        string? confirmation,
        string? decisionNotes,
        CancellationToken cancellationToken = default)
    {
        if (!await IsActiveAdminAsync(adminId))
            return ServiceResult.Fail("Only an authorized Administrator can disable an account.");

        var cleanNotes = AuditService.CleanMultiline(decisionNotes, 2000) ?? "";
        if (cleanNotes.Length < 5)
            return ServiceResult.Fail("Enter administrative decision notes before disabling the account.");

        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        var incident = await db.SecurityIncidents.SingleOrDefaultAsync(i => i.IncidentId == incidentId, cancellationToken);
        if (incident is null)
            return ServiceResult.Fail("Incident was not found.");
        if (incident.Status != IncidentStatuses.Escalated)
            return ServiceResult.Fail("Account actions from an incident are only permitted on escalated incidents.");

        var disableResult = await _userAdmin.SetActiveAsync(adminId, incident.EmployeeId, active: false, confirmation, cancellationToken);
        if (!disableResult.Succeeded)
            return disableResult;

        await _sessions.RevokeAllForUserAsync(incident.EmployeeId, adminId, $"Account disabled under escalated incident {incident.IncidentCode}", cancellationToken);

        var now = _time.GetUtcNow().UtcDateTime;
        incident.AdminDecisionNotes = cleanNotes;
        incident.AdminActionSummary = "Account temporarily disabled";
        incident.UpdatedAtUtc = now;
        incident.LastUpdatedById = adminId;

        db.SecurityIncidentHistories.Add(new SecurityIncidentHistory
        {
            IncidentId = incident.IncidentId,
            PreviousStatus = incident.Status,
            NewStatus = incident.Status,
            ActionName = "Account Temporarily Disabled",
            ChangedByUserId = adminId,
            ChangedByRole = Roles.DisplayName(Roles.Administrator),
            Notes = cleanNotes,
            OccurredAtUtc = now
        });
        await db.SaveChangesAsync(cancellationToken);

        if (!string.IsNullOrEmpty(incident.AssignedOfficerId))
        {
            await _notifications.NotifyUserAsync(
                incident.AssignedOfficerId,
                $"Administrator disabled account for {incident.IncidentCode}",
                $"Administrator temporarily disabled the employee account for escalated incident {incident.IncidentCode}.",
                NotificationCategories.AccountAction,
                Severities.High,
                $"/Monitoring/Incidents/Details?id={incident.IncidentId}",
                incident.IncidentId,
                cancellationToken: cancellationToken);
        }

        return ServiceResult.Ok("Employee account temporarily disabled and active sessions revoked.");
    }

    public async Task<ServiceResult> AdminRestoreAccountAsync(
        long incidentId,
        string adminId,
        string? confirmation,
        string? decisionNotes,
        CancellationToken cancellationToken = default)
    {
        if (!await IsActiveAdminAsync(adminId))
            return ServiceResult.Fail("Only an authorized Administrator can restore an account.");

        var cleanNotes = AuditService.CleanMultiline(decisionNotes, 2000) ?? "";
        if (cleanNotes.Length < 5)
            return ServiceResult.Fail("Enter verification and decision notes before restoring the account.");

        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        var incident = await db.SecurityIncidents.SingleOrDefaultAsync(i => i.IncidentId == incidentId, cancellationToken);
        if (incident is null)
            return ServiceResult.Fail("Incident was not found.");
        if (incident.Status != IncidentStatuses.Escalated)
            return ServiceResult.Fail("Account restoration from an incident requires Escalated status.");

        var restoreResult = await _userAdmin.SetActiveAsync(adminId, incident.EmployeeId, active: true, confirmation, cancellationToken);
        if (!restoreResult.Succeeded)
            return restoreResult;

        var now = _time.GetUtcNow().UtcDateTime;
        incident.AdminDecisionNotes = cleanNotes;
        incident.AdminActionSummary = "Account restored after verification";
        incident.UpdatedAtUtc = now;
        incident.LastUpdatedById = adminId;

        db.SecurityIncidentHistories.Add(new SecurityIncidentHistory
        {
            IncidentId = incident.IncidentId,
            PreviousStatus = incident.Status,
            NewStatus = incident.Status,
            ActionName = "Account Restored",
            ChangedByUserId = adminId,
            ChangedByRole = Roles.DisplayName(Roles.Administrator),
            Notes = cleanNotes,
            OccurredAtUtc = now
        });
        await db.SaveChangesAsync(cancellationToken);

        await _notifications.NotifyUserAsync(
            incident.EmployeeId,
            $"Account restored ({incident.IncidentCode})",
            "An Administrator has restored your account after verification.",
            NotificationCategories.AccountAction,
            Severities.Info,
            $"/Employee/Incidents/Details?id={incident.IncidentId}",
            incident.IncidentId,
            cancellationToken: cancellationToken);

        return ServiceResult.Ok("Employee account restored.");
    }

    public async Task<TemporaryPasswordResult> AdminInitiatePasswordResetAsync(
        long incidentId,
        string adminId,
        string? decisionNotes,
        CancellationToken cancellationToken = default)
    {
        if (!await IsActiveAdminAsync(adminId))
            return new TemporaryPasswordResult { Message = "Only an authorized Administrator can initiate a password reset." };

        var cleanNotes = AuditService.CleanMultiline(decisionNotes, 2000) ?? "Temporary password issued during escalated incident remediation.";

        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        var incident = await db.SecurityIncidents.SingleOrDefaultAsync(i => i.IncidentId == incidentId, cancellationToken);
        if (incident is null)
            return new TemporaryPasswordResult { Message = "Incident was not found." };
        if (incident.Status != IncidentStatuses.Escalated)
            return new TemporaryPasswordResult { Message = "Password reset from an incident requires Escalated status." };

        var resetResult = await _userAdmin.ResetPasswordAsync(adminId, incident.EmployeeId, cancellationToken);
        if (!resetResult.Succeeded)
            return resetResult;

        await _sessions.RevokeAllForUserAsync(incident.EmployeeId, adminId, $"Password reset under escalated incident {incident.IncidentCode}", cancellationToken);

        var now = _time.GetUtcNow().UtcDateTime;
        incident.AdminDecisionNotes = cleanNotes;
        incident.AdminActionSummary = "Temporary password reset issued";
        incident.UpdatedAtUtc = now;
        incident.LastUpdatedById = adminId;

        db.SecurityIncidentHistories.Add(new SecurityIncidentHistory
        {
            IncidentId = incident.IncidentId,
            PreviousStatus = incident.Status,
            NewStatus = incident.Status,
            ActionName = "Password Reset Initiated",
            ChangedByUserId = adminId,
            ChangedByRole = Roles.DisplayName(Roles.Administrator),
            Notes = cleanNotes,
            OccurredAtUtc = now
        });
        await db.SaveChangesAsync(cancellationToken);

        await _notifications.NotifyUserAsync(
            incident.EmployeeId,
            $"Password reset initiated ({incident.IncidentCode})",
            "An Administrator initiated a password reset for your account. Obtain your temporary password through a trusted channel and change it on sign-in.",
            NotificationCategories.AccountAction,
            Severities.High,
            $"/Employee/Incidents/Details?id={incident.IncidentId}",
            incident.IncidentId,
            cancellationToken: cancellationToken);

        return resetResult;
    }

    public async Task<ServiceResult> AdminRecordDecisionAsync(
        long incidentId,
        string adminId,
        string decisionNotes,
        string? requiredEmployeeAction,
        bool markActionRequired,
        CancellationToken cancellationToken = default)
    {
        if (!await IsActiveAdminAsync(adminId))
            return ServiceResult.Fail("Only an authorized Administrator can record administrative decisions.");

        var cleanNotes = AuditService.CleanMultiline(decisionNotes, 2000) ?? "";
        if (cleanNotes.Length < 5)
            return ServiceResult.Fail("Enter administrative decision notes.");

        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        var incident = await db.SecurityIncidents.SingleOrDefaultAsync(i => i.IncidentId == incidentId, cancellationToken);
        if (incident is null)
            return ServiceResult.Fail("Incident was not found.");
        if (incident.Status != IncidentStatuses.Escalated)
            return ServiceResult.Fail("Only escalated incidents accept administrative decisions.");

        var now = _time.GetUtcNow().UtcDateTime;
        var prevStatus = incident.Status;

        incident.AdminDecisionNotes = cleanNotes;
        incident.AdminActionSummary = markActionRequired ? "Returned to employee / officer for required action" : "Administrative review recorded";
        if (markActionRequired)
        {
            incident.Status = IncidentStatuses.ActionRequired;
            incident.ResponsibleRole = "Employee / Security Officer";
            var cleanAction = AuditService.Clean(requiredEmployeeAction, 500);
            if (!string.IsNullOrWhiteSpace(cleanAction))
                incident.RequiredEmployeeAction = cleanAction;
        }
        incident.UpdatedAtUtc = now;
        incident.LastUpdatedById = adminId;

        db.SecurityIncidentHistories.Add(new SecurityIncidentHistory
        {
            IncidentId = incident.IncidentId,
            PreviousStatus = prevStatus,
            NewStatus = incident.Status,
            ActionName = markActionRequired ? "Administrator Requested Action" : "Administrative Decision Recorded",
            ChangedByUserId = adminId,
            ChangedByRole = Roles.DisplayName(Roles.Administrator),
            Notes = cleanNotes,
            OccurredAtUtc = now
        });
        await db.SaveChangesAsync(cancellationToken);

        await _audit.WriteAsync(new AuditWrite
        {
            EventType = EventTypes.IncidentUpdated,
            Outcome = Outcomes.Success,
            ActorUserId = adminId,
            TargetUserId = incident.EmployeeId,
            Details = $"Incident={incident.IncidentCode}; AdminDecisionRecorded; Status={incident.Status}"
        }, cancellationToken);

        await _notifications.NotifyUserAsync(
            incident.EmployeeId,
            $"Update on incident {incident.IncidentCode}",
            markActionRequired
                ? $"Administrator requested action: {incident.RequiredEmployeeAction ?? cleanNotes}"
                : $"Administrator recorded a review update on your escalated incident.",
            markActionRequired ? NotificationCategories.ActionRequired : NotificationCategories.IncidentUpdated,
            markActionRequired ? Severities.High : Severities.Info,
            $"/Employee/Incidents/Details?id={incident.IncidentId}",
            incident.IncidentId,
            cancellationToken: cancellationToken);

        return ServiceResult.Ok("Administrative decision saved.");
    }

    private static async Task SyncLinkedAlertAsync(
        ApplicationDbContext db,
        SecurityIncident incident,
        string alertStatus,
        string investigationStatus,
        string actorId,
        string notes,
        DateTime now,
        CancellationToken cancellationToken)
    {
        if (!incident.LinkedAlertId.HasValue)
            return;

        var alert = await db.SecurityAlerts.SingleOrDefaultAsync(a => a.AlertId == incident.LinkedAlertId.Value, cancellationToken);
        if (alert is not null)
        {
            alert.ResponsibleOfficerId ??= actorId;
            if (alertStatus == AlertStatuses.Acknowledged && alert.Status == AlertStatuses.Open)
            {
                alert.Status = AlertStatuses.Acknowledged;
                alert.AcknowledgedAtUtc = now;
                alert.AcknowledgedById = actorId;
            }
            else if (alertStatus == AlertStatuses.Resolved)
            {
                alert.Status = AlertStatuses.Resolved;
                alert.ResolvedAtUtc = now;
                alert.ResolvedById = actorId;
            }
        }

        var record = await db.InvestigationRecords.SingleOrDefaultAsync(r => r.AlertId == incident.LinkedAlertId.Value, cancellationToken);
        if (record is null)
        {
            record = new InvestigationRecord
            {
                AlertId = incident.LinkedAlertId.Value,
                AssignedOfficerId = actorId,
                CreatedAtUtc = now
            };
            db.InvestigationRecords.Add(record);
        }

        record.Status = investigationStatus;
        record.Notes = notes.Length <= 2000 ? notes : notes[..2000];
        record.UpdatedAtUtc = now;
        record.ClosedAtUtc = investigationStatus == InvestigationStatuses.Closed ? now : null;
    }

    private async Task<bool> IsActiveRoleAsync(string userId, string role)
    {
        var user = await _users.FindByIdAsync(userId);
        return user is { IsActive: true } && await _users.IsInRoleAsync(user, role);
    }

    private async Task<bool> IsActiveAdminAsync(string userId)
    {
        var user = await _users.FindByIdAsync(userId);
        return user is { IsActive: true }
            && (await _users.IsInRoleAsync(user, Roles.Administrator) || await _users.IsInRoleAsync(user, Roles.Superadmin));
    }

    private async Task<bool> IsActiveMonitoringOfficerAsync(string userId)
    {
        var user = await _users.FindByIdAsync(userId);
        return user is { IsActive: true }
            && (await _users.IsInRoleAsync(user, Roles.SecurityOfficer)
                || await _users.IsInRoleAsync(user, Roles.Administrator)
                || await _users.IsInRoleAsync(user, Roles.Superadmin));
    }

    private async Task<string> GetActorRoleLabelAsync(string userId)
    {
        var user = await _users.FindByIdAsync(userId);
        if (user is null)
            return "Staff";
        var roles = await _users.GetRolesAsync(user);
        return roles.Select(Roles.DisplayName).FirstOrDefault() ?? "Staff";
    }

    private static string GenerateIncidentCode(DateTime utcNow)
    {
        var suffix = RandomNumberGenerator.GetString("ABCDEFGHJKLMNPQRSTUVWXYZ23456789", 4);
        return $"INC-{utcNow:yyyyMMdd}-{suffix}";
    }
}

