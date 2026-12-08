using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SecureGate1.Models;
using SecureGate1.Security;
using SecureGate1.Services;

namespace SecureGate1.Pages.Account;

[AllowAnonymous]
public class LogoutModel : PageModel
{
    private readonly SignInManager<ApplicationUser> _signIn;
    private readonly AuditService _audit;
    private readonly SessionService _sessions;

    public LogoutModel(SignInManager<ApplicationUser> signIn, AuditService audit, SessionService sessions)
    {
        _signIn = signIn;
        _audit = audit;
        _sessions = sessions;
    }

    public IActionResult OnGet() => RedirectToPage("Login");

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var sessionId = User.FindFirstValue(AppClaims.SessionId);
        if (!string.IsNullOrEmpty(userId))
        {
            await _sessions.RevokeSessionOnLogoutAsync(userId, sessionId, cancellationToken);
            await _audit.WriteAsync(new AuditWrite
            {
                EventType = EventTypes.Logout,
                Outcome = Outcomes.Success,
                ActorUserId = userId,
                TargetUserId = userId,
                Details = "User signed out."
            }, cancellationToken);
        }

        await _signIn.SignOutAsync();
        await HttpContext.SignOutAsync(AuthSchemes.PreAuth);
        return RedirectToPage("Login");
    }
}
