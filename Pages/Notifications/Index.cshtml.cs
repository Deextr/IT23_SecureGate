using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using SecureGate1.Security;
using SecureGate1.Services;

namespace SecureGate1.Pages.Notifications;

public class IndexModel : PageModel
{
    private readonly NotificationService _notifications;
    private readonly SecurityPolicyOptions _policy;

    public IndexModel(NotificationService notifications, IOptions<SecurityPolicyOptions> policy)
    {
        _notifications = notifications;
        _policy = policy.Value;
    }

    public NotificationPage Results { get; private set; } = new();

    [BindProperty(SupportsGet = true)]
    public bool UnreadOnly { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Category { get; set; }

    [BindProperty(SupportsGet = true)]
    public int PageNumber { get; set; } = 1;

    public int PageSize => _policy.PageSize;
    public int RangeStart => Results.Total == 0 ? 0 : (PageNumber - 1) * PageSize + 1;
    public int RangeEnd => Results.Total == 0 ? 0 : Math.Min(Results.Total, PageNumber * PageSize);

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        PageNumber = Math.Max(1, PageNumber);
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        Results = await _notifications.SearchAsync(userId, UnreadOnly, Category, PageNumber, PageSize, cancellationToken);
        if (PageNumber > Results.TotalPages && Results.TotalPages > 0)
        {
            PageNumber = Results.TotalPages;
            Results = await _notifications.SearchAsync(userId, UnreadOnly, Category, PageNumber, PageSize, cancellationToken);
        }
    }

    public async Task<IActionResult> OnPostMarkReadAsync(long id, string? returnUrl, CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        await _notifications.MarkAsReadAsync(userId, id, cancellationToken);
        if (IsFetchRequest())
        {
            var unread = await _notifications.GetUnreadCountAsync(userId, cancellationToken);
            return new JsonResult(new { ok = true, unreadCount = unread });
        }
        if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
            return LocalRedirect(returnUrl);
        return RedirectToPage(new { unreadOnly = UnreadOnly, category = Category, pageNumber = PageNumber });
    }

    public async Task<IActionResult> OnPostMarkAllReadAsync(CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var count = await _notifications.MarkAllAsReadAsync(userId, cancellationToken);
        if (IsFetchRequest())
            return new JsonResult(new { ok = true, unreadCount = 0, marked = count });
        TempData["Success"] = count > 0
            ? $"Marked {count} notification{(count == 1 ? "" : "s")} as read."
            : "All notifications are already read.";
        return RedirectToPage(new { unreadOnly = UnreadOnly, category = Category, pageNumber = PageNumber });
    }

    private bool IsFetchRequest() =>
        string.Equals(Request.Headers["X-Requested-With"], "fetch", StringComparison.OrdinalIgnoreCase);

    public async Task<IActionResult> OnPostOpenAsync(long id, string? linkUrl, CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        await _notifications.MarkAsReadAsync(userId, id, cancellationToken);
        if (!string.IsNullOrWhiteSpace(linkUrl) && Url.IsLocalUrl(linkUrl))
            return LocalRedirect(linkUrl);

        return RedirectToPage();
    }
}

