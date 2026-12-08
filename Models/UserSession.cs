namespace SecureGate1.Models;

public class UserSession
{
    public string SessionId { get; set; } = "";
    public string UserId { get; set; } = "";
    public string? IpAddress { get; set; }
    public string? UserAgent { get; set; }
    public string DeviceName { get; set; } = "Unknown device";
    public string BrowserName { get; set; } = "Unknown browser";
    public string DeviceFingerprint { get; set; } = "";
    public DateTime CreatedAtUtc { get; set; }
    public DateTime LastActivityAtUtc { get; set; }
    public DateTime ExpiresAtUtc { get; set; }
    public bool IsRevoked { get; set; }
    public DateTime? RevokedAtUtc { get; set; }
    public string? RevokedByUserId { get; set; }
    public string? RevocationReason { get; set; }
    public ApplicationUser User { get; set; } = null!;
}

