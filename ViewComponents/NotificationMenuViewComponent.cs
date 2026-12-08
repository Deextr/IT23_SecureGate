using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using SecureGate1.Models;
using SecureGate1.Services;

namespace SecureGate1.ViewComponents;

public class NotificationMenuViewComponent : ViewComponent
{
    private readonly NotificationService _notifications;

    public NotificationMenuViewComponent(NotificationService notifications)
    {
        _notifications = notifications;
    }

    public async Task<IViewComponentResult> InvokeAsync()
    {
        var userId = HttpContext.User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userId))
            return Content(string.Empty);

        var unread = await _notifications.GetUnreadCountAsync(userId);
        var recent = await _notifications.GetRecentAsync(userId, 6);

        return View(new NotificationMenuModel
        {
            UnreadCount = unread,
            Recent = recent,
            ReturnUrl = HttpContext.Request.Path + HttpContext.Request.QueryString
        });
    }
}

