using SecureGate1.Models;

namespace SecureGate1.Models;

public sealed class NotificationMenuModel
{
    public int UnreadCount { get; init; }
    public IReadOnlyList<SecurityNotification> Recent { get; init; } = [];
    public string ReturnUrl { get; init; } = "/Dashboard";
}

