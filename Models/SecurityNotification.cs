namespace SecureGate1.Models;

public class SecurityNotification
{
    public long NotificationId { get; set; }
    public string UserId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Message { get; set; } = "";
    public string Category { get; set; } = NotificationCategories.General;
    public string Severity { get; set; } = Severities.Info;
    public string? LinkUrl { get; set; }
    public long? RelatedIncidentId { get; set; }
    public long? RelatedAuditEventId { get; set; }
    public bool IsRead { get; set; }
    public DateTime? ReadAtUtc { get; set; }
    public DateTime CreatedAtUtc { get; set; }

    public ApplicationUser User { get; set; } = null!;
    public SecurityIncident? RelatedIncident { get; set; }
}

public static class NotificationCategories
{
    public const string General = "General";
    public const string NewDeviceLogin = "NewDeviceLogin";
    public const string SecurityAlert = "SecurityAlert";
    public const string PasswordChanged = "PasswordChanged";
    public const string MfaChanged = "MfaChanged";
    public const string SessionTerminated = "SessionTerminated";
    public const string IncidentSubmitted = "IncidentSubmitted";
    public const string IncidentUpdated = "IncidentUpdated";
    public const string IncidentEscalated = "IncidentEscalated";
    public const string IncidentResolved = "IncidentResolved";
    public const string ActionRequired = "ActionRequired";
    public const string AssistanceUpdated = "AssistanceUpdated";
    public const string AccountAction = "AccountAction";

    public static string Label(string category) => category switch
    {
        NewDeviceLogin => "New Device Login",
        SecurityAlert => "Security Alert",
        PasswordChanged => "Password Change",
        MfaChanged => "MFA Configuration",
        SessionTerminated => "Session Security",
        IncidentSubmitted => "New Incident",
        IncidentUpdated => "Incident Update",
        IncidentEscalated => "Escalated Incident",
        IncidentResolved => "Incident Resolution",
        ActionRequired => "Action Required",
        AssistanceUpdated => "Account Assistance",
        AccountAction => "Account Status",
        _ => "Notification"
    };
}

