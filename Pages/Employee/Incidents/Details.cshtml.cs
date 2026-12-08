using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SecureGate1.Models;
using SecureGate1.Services;

namespace SecureGate1.Pages.Employee.Incidents;

public class DetailsModel : PageModel
{
    private readonly IncidentService _incidents;

    public DetailsModel(IncidentService incidents)
    {
        _incidents = incidents;
    }

    public SecurityIncident? Incident { get; private set; }
    public ParsedUserAgent? RelatedDevice { get; private set; }

    public async Task<IActionResult> OnGetAsync(long id, CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        Incident = await _incidents.GetDetailForEmployeeAsync(userId, id, cancellationToken);
        if (Incident is null)
            return NotFound();

        if (Incident.RelatedAuditEvent is not null)
            RelatedDevice = UserAgentParser.Parse(Incident.RelatedAuditEvent.UserAgent);

        return Page();
    }
}

