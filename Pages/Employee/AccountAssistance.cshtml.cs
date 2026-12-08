using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SecureGate1.Models;
using SecureGate1.Services;

namespace SecureGate1.Pages.Employee;

public class AccountAssistanceModel : PageModel
{
    private readonly MfaResetService _resets;

    public AccountAssistanceModel(MfaResetService resets)
    {
        _resets = resets;
    }

    [BindProperty]
    public string RequestType { get; set; } = AssistanceRequestTypes.MfaProblem;

    [BindProperty]
    public string Details { get; set; } = "";

    public IReadOnlyList<MfaResetListItem> Requests { get; private set; } = [];
    public bool HasPendingRequest => Requests.Any(r => r.Status == ResetRequestStatuses.Pending);

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        Requests = await _resets.ListForEmployeeAsync(userId, cancellationToken);
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var result = await _resets.SubmitEmployeeAssistanceAsync(userId, RequestType, Details, cancellationToken);
        if (!result.Succeeded)
        {
            ModelState.AddModelError(string.Empty, result.Message);
            Requests = await _resets.ListForEmployeeAsync(userId, cancellationToken);
            return Page();
        }

        TempData["Success"] = result.Message;
        return RedirectToPage();
    }
}

