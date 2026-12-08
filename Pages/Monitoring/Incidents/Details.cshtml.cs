using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SecureGate1.Security;
using SecureGate1.Services;

namespace SecureGate1.Pages.Monitoring.Incidents;

public class DetailsModel : PageModel
{
    private readonly IncidentService _incidents;
    private readonly StepUpGuard _stepUp;

    public DetailsModel(IncidentService incidents, StepUpGuard stepUp)
    {
        _incidents = incidents;
        _stepUp = stepUp;
    }

    public IncidentMonitoringDetail? Detail { get; private set; }
    public bool IsSecurityOfficer { get; private set; }
    public bool IsAdministrator { get; private set; }

    public async Task<IActionResult> OnGetAsync(long id, CancellationToken cancellationToken)
    {
        Detail = await _incidents.GetDetailForMonitoringAsync(id, cancellationToken);
        if (Detail is null)
            return NotFound();

        IsSecurityOfficer = User.IsInRole(Roles.SecurityOfficer);
        IsAdministrator = User.IsInRole(Roles.Administrator) || User.IsInRole(Roles.Superadmin);
        return Page();
    }

    public async Task<IActionResult> OnPostStartInvestigationAsync(long id, string? investigationNotes, CancellationToken cancellationToken)
    {
        if (!User.IsInRole(Roles.SecurityOfficer))
            return Forbid();

        var actorId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var result = await _incidents.StartInvestigationAsync(id, actorId, investigationNotes, cancellationToken);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Message;
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostMarkFalseAlarmAsync(long id, string investigationNotes, string resolutionRemarks, CancellationToken cancellationToken)
    {
        if (!User.IsInRole(Roles.SecurityOfficer) && !User.IsInRole(Roles.Administrator) && !User.IsInRole(Roles.Superadmin))
            return Forbid();

        var actorId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var result = await _incidents.MarkFalseAlarmAsync(id, actorId, investigationNotes, resolutionRemarks, cancellationToken);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Message;
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostClassifyActionRequiredAsync(long id, string investigationNotes, string requiredEmployeeAction, CancellationToken cancellationToken)
    {
        if (!User.IsInRole(Roles.SecurityOfficer) && !User.IsInRole(Roles.Administrator) && !User.IsInRole(Roles.Superadmin))
            return Forbid();

        var actorId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var result = await _incidents.ClassifySuspiciousRequiresActionAsync(id, actorId, investigationNotes, requiredEmployeeAction, cancellationToken);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Message;
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostConfirmUnauthorizedAsync(
        long id,
        string investigationNotes,
        string? requiredEmployeeAction,
        bool escalateImmediately,
        CancellationToken cancellationToken)
    {
        if (!User.IsInRole(Roles.SecurityOfficer))
            return Forbid();

        var actorId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var result = await _incidents.ConfirmUnauthorizedAccessAsync(id, actorId, investigationNotes, requiredEmployeeAction, escalateImmediately, cancellationToken);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Message;
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostEscalateAsync(long id, string investigationNotes, CancellationToken cancellationToken)
    {
        if (!User.IsInRole(Roles.SecurityOfficer))
            return Forbid();

        var actorId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var result = await _incidents.EscalateToAdminAsync(id, actorId, investigationNotes, cancellationToken);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Message;
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostResolveAsync(long id, string resolutionRemarks, string? investigationNotes, CancellationToken cancellationToken)
    {
        if (!User.IsInRole(Roles.SecurityOfficer) && !User.IsInRole(Roles.Administrator) && !User.IsInRole(Roles.Superadmin))
            return Forbid();

        var actorId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var result = await _incidents.ResolveIncidentAsync(id, actorId, resolutionRemarks, investigationNotes, cancellationToken);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Message;
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostAdminRecordDecisionAsync(
        long id,
        string decisionNotes,
        string? requiredEmployeeAction,
        bool markActionRequired,
        CancellationToken cancellationToken)
    {
        if (!User.IsInRole(Roles.Administrator) && !User.IsInRole(Roles.Superadmin))
            return Forbid();

        var gate = await GateAdminAsync(id);
        if (gate is not null)
            return gate;

        var actorId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var result = await _incidents.AdminRecordDecisionAsync(id, actorId, decisionNotes, requiredEmployeeAction, markActionRequired, cancellationToken);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Message;
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostAdminDisableAccountAsync(long id, string? confirmation, string decisionNotes, CancellationToken cancellationToken)
    {
        if (!User.IsInRole(Roles.Administrator) && !User.IsInRole(Roles.Superadmin))
            return Forbid();

        var gate = await GateAdminAsync(id);
        if (gate is not null)
            return gate;

        var actorId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var result = await _incidents.AdminDisableAccountAsync(id, actorId, confirmation, decisionNotes, cancellationToken);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Message;
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostAdminRestoreAccountAsync(long id, string? confirmation, string decisionNotes, CancellationToken cancellationToken)
    {
        if (!User.IsInRole(Roles.Administrator) && !User.IsInRole(Roles.Superadmin))
            return Forbid();

        var gate = await GateAdminAsync(id);
        if (gate is not null)
            return gate;

        var actorId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var result = await _incidents.AdminRestoreAccountAsync(id, actorId, confirmation, decisionNotes, cancellationToken);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Message;
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostAdminResetPasswordAsync(long id, string? decisionNotes, CancellationToken cancellationToken)
    {
        if (!User.IsInRole(Roles.Administrator) && !User.IsInRole(Roles.Superadmin))
            return Forbid();

        var gate = await GateAdminAsync(id);
        if (gate is not null)
            return gate;

        var actorId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var result = await _incidents.AdminInitiatePasswordResetAsync(id, actorId, decisionNotes, cancellationToken);
        if (!result.Succeeded)
        {
            TempData["Error"] = result.Message;
        }
        else
        {
            TempData["TemporaryPassword"] = result.TemporaryPassword;
            TempData["Success"] = result.Message;
        }

        return RedirectToPage(new { id });
    }

    private async Task<IActionResult?> GateAdminAsync(long id)
    {
        if (await _stepUp.IsFreshAsync(User))
            return null;

        return RedirectToPage("/Account/Reauthenticate", new
        {
            returnUrl = Url.Page("/Monitoring/Incidents/Details", new { id })!
        });
    }
}

