namespace SecureGate1.Models;

public class SecurityIncident
{
    public long IncidentId { get; set; }
    public string IncidentCode { get; set; } = "";
    public string EmployeeId { get; set; } = "";
    public long? RelatedAuditEventId { get; set; }
    public long? LinkedAlertId { get; set; }
    public string Category { get; set; } = "";
    public string Description { get; set; } = "";
    public DateTime? ActivityOccurredAtUtc { get; set; }
    public string Status { get; set; } = IncidentStatuses.PendingInvestigation;
    public string? AssignedOfficerId { get; set; }
    public string? EscalatedByOfficerId { get; set; }
    public string ResponsibleRole { get; set; } = "Security Officer";
    public string AssessmentOutcome { get; set; } = IncidentAssessments.None;
    public string? InvestigationNotes { get; set; }
    public string? ResolutionRemarks { get; set; }
    public string? RequiredEmployeeAction { get; set; }
    public string? AdminDecisionNotes { get; set; }
    public string? AdminActionSummary { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public DateTime? EscalatedAtUtc { get; set; }
    public DateTime? ResolvedAtUtc { get; set; }
    public string? LastUpdatedById { get; set; }

    public ApplicationUser Employee { get; set; } = null!;
    public ApplicationUser? AssignedOfficer { get; set; }
    public AuthenticationAuditLog? RelatedAuditEvent { get; set; }
    public SecurityAlert? LinkedAlert { get; set; }
    public ICollection<SecurityIncidentHistory> History { get; set; } = new List<SecurityIncidentHistory>();
}

public static class IncidentCategories
{
    public const string UnrecognizedLogin = "UnrecognizedLogin";
    public const string UnauthorizedAccountAccess = "UnauthorizedAccountAccess";
    public const string SuspiciousDevice = "SuspiciousDevice";
    public const string SuspiciousLoginLocation = "SuspiciousLoginLocation";
    public const string OtherSecurityConcern = "OtherSecurityConcern";

    public static readonly IReadOnlyList<string> All =
    [
        UnrecognizedLogin,
        UnauthorizedAccountAccess,
        SuspiciousDevice,
        SuspiciousLoginLocation,
        OtherSecurityConcern
    ];

    public static readonly IReadOnlySet<string> ValidSet = new HashSet<string>(All, StringComparer.Ordinal);

    public static string Label(string category) => category switch
    {
        UnrecognizedLogin => "Unrecognized Login",
        UnauthorizedAccountAccess => "Unauthorized Account Access",
        SuspiciousDevice => "Suspicious Device",
        SuspiciousLoginLocation => "Suspicious Login Location",
        OtherSecurityConcern => "Other Security Concern",
        _ => category
    };
}

public static class IncidentStatuses
{
    public const string PendingInvestigation = "PendingInvestigation";
    public const string UnderInvestigation = "UnderInvestigation";
    public const string Escalated = "Escalated";
    public const string ActionRequired = "ActionRequired";
    public const string Resolved = "Resolved";
    public const string ClosedFalseAlarm = "ClosedFalseAlarm";

    public static readonly IReadOnlyList<string> All =
    [
        PendingInvestigation,
        UnderInvestigation,
        Escalated,
        ActionRequired,
        Resolved,
        ClosedFalseAlarm
    ];

    public static readonly IReadOnlySet<string> ValidSet = new HashSet<string>(All, StringComparer.Ordinal);

    public static readonly IReadOnlySet<string> OpenSet = new HashSet<string>(StringComparer.Ordinal)
    {
        PendingInvestigation,
        UnderInvestigation,
        Escalated,
        ActionRequired
    };

    public static readonly string[] TerminalStatuses =
    [
        Resolved,
        ClosedFalseAlarm
    ];

    public static readonly IReadOnlySet<string> TerminalSet = new HashSet<string>(TerminalStatuses, StringComparer.Ordinal);

    public static string Label(string status) => status switch
    {
        PendingInvestigation => "Pending Investigation",
        UnderInvestigation => "Under Investigation",
        Escalated => "Escalated",
        ActionRequired => "Action Required",
        Resolved => "Resolved",
        ClosedFalseAlarm => "Closed – False Alarm",
        _ => status
    };

    public static string BadgeClass(string status) => status switch
    {
        PendingInvestigation => "sg-badge-warn",
        UnderInvestigation => "sg-badge",
        Escalated => "sg-badge-bad",
        ActionRequired => "sg-badge-bad",
        Resolved => "sg-badge-good",
        ClosedFalseAlarm => "sg-badge-neutral",
        _ => "sg-badge-neutral"
    };
}

public static class IncidentAssessments
{
    public const string None = "None";
    public const string FalseAlarm = "FalseAlarm";
    public const string SuspiciousRequiresAction = "SuspiciousRequiresAction";
    public const string ConfirmedUnauthorizedAccess = "ConfirmedUnauthorizedAccess";

    public static readonly IReadOnlySet<string> ValidSet = new HashSet<string>(StringComparer.Ordinal)
    {
        None, FalseAlarm, SuspiciousRequiresAction, ConfirmedUnauthorizedAccess
    };

    public static string Label(string outcome) => outcome switch
    {
        FalseAlarm => "False alarm",
        SuspiciousRequiresAction => "Suspicious / requires action",
        ConfirmedUnauthorizedAccess => "Confirmed unauthorized access",
        _ => "Pending assessment"
    };
}

