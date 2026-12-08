namespace SecureGate1.Models;

public class SecurityIncidentHistory
{
    public long HistoryId { get; set; }
    public long IncidentId { get; set; }
    public string? PreviousStatus { get; set; }
    public string NewStatus { get; set; } = "";
    public string ActionName { get; set; } = "";
    public string ChangedByUserId { get; set; } = "";
    public string ChangedByRole { get; set; } = "";
    public string? Notes { get; set; }
    public DateTime OccurredAtUtc { get; set; }

    public SecurityIncident Incident { get; set; } = null!;
    public ApplicationUser ChangedByUser { get; set; } = null!;
}

