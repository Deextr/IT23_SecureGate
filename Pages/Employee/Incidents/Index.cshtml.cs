using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using SecureGate1.Models;
using SecureGate1.Security;
using SecureGate1.Services;

namespace SecureGate1.Pages.Employee.Incidents;

public class IndexModel : PageModel
{
    private readonly IncidentService _incidents;
    private readonly LoginActivityService _loginActivity;
    private readonly SecurityPolicyOptions _policy;

    public IndexModel(
        IncidentService incidents,
        LoginActivityService loginActivity,
        IOptions<SecurityPolicyOptions> policy)
    {
        _incidents = incidents;
        _loginActivity = loginActivity;
        _policy = policy.Value;
    }

    public IncidentPage Results { get; private set; } = new();
    public IReadOnlyList<LoginActivityItem> RecentLogins { get; private set; } = [];

    [BindProperty(SupportsGet = true)]
    public string? Status { get; set; }

    [BindProperty(SupportsGet = true)]
    public int PageNumber { get; set; } = 1;

    [BindProperty]
    public string ReportCategory { get; set; } = IncidentCategories.UnrecognizedLogin;

    [BindProperty]
    public long? ReportRelatedAuditEventId { get; set; }

    [BindProperty]
    public string? ReportActivityOccurredAtLocal { get; set; }

    [BindProperty]
    public string ReportDescription { get; set; } = "";

    public bool OpenReportModal { get; private set; }
    public string? ReportModalError { get; private set; }
    public int PageSize => _policy.PageSize;
    public int RangeStart => Results.Total == 0 ? 0 : (PageNumber - 1) * PageSize + 1;
    public int RangeEnd => Results.Total == 0 ? 0 : Math.Min(Results.Total, PageNumber * PageSize);

    public async Task OnGetAsync(string? report, long? eventId, CancellationToken cancellationToken)
    {
        PageNumber = Math.Max(1, PageNumber);
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        await LoadListAndOptionsAsync(userId, cancellationToken);

        if (TempData["ReportModalError"] is string error)
        {
            ReportModalError = error;
            OpenReportModal = true;
        }

        if (string.Equals(report, "open", StringComparison.OrdinalIgnoreCase))
            OpenReportModal = true;

        if (eventId.HasValue)
        {
            var selected = await _loginActivity.FindOwnEventAsync(userId, eventId.Value, cancellationToken);
            if (selected is not null)
            {
                ReportRelatedAuditEventId = selected.EventId;
                ReportActivityOccurredAtLocal = selected.OccurredAtUtc.ToLocalTime().ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture);
                OpenReportModal = true;
            }
        }
    }

    public async Task<IActionResult> OnPostReportAsync(CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var isFetch = string.Equals(Request.Headers["X-Requested-With"], "fetch", StringComparison.OrdinalIgnoreCase);

        DateTime? activityUtc = null;
        if (!string.IsNullOrWhiteSpace(ReportActivityOccurredAtLocal))
        {
            if (DateTime.TryParseExact(ReportActivityOccurredAtLocal, "yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var parsedLocal))
            {
                activityUtc = parsedLocal.ToUniversalTime();
            }
            else
            {
                const string dateMsg = "Enter a valid date and time for the reported activity.";
                if (isFetch)
                    return BadRequest(new { ok = false, message = dateMsg });

                TempData["ReportModalError"] = dateMsg;
                return RedirectToPage(new { status = Status, pageNumber = PageNumber, report = "open" });
            }
        }

        var (result, incidentId, incidentCode) = await _incidents.CreateReportAsync(
            userId,
            ReportCategory,
            ReportDescription,
            ReportRelatedAuditEventId,
            activityUtc,
            cancellationToken);

        if (!result.Succeeded)
        {
            if (isFetch)
                return BadRequest(new { ok = false, message = result.Message });

            TempData["ReportModalError"] = result.Message;
            return RedirectToPage(new { status = Status, pageNumber = PageNumber, report = "open" });
        }

        if (isFetch && incidentId.HasValue)
        {
            var created = await _incidents.GetDetailForEmployeeAsync(userId, incidentId.Value, cancellationToken);
            if (created is not null)
            {
                return new JsonResult(new
                {
                    ok = true,
                    message = result.Message,
                    incident = new
                    {
                        incidentId = created.IncidentId,
                        incidentCode = created.IncidentCode,
                        categoryLabel = IncidentCategories.Label(created.Category),
                        relatedIp = created.RelatedAuditEvent?.IpAddress ?? "",
                        createdAt = DisplayTime.Local(created.CreatedAtUtc),
                        statusLabel = IncidentStatuses.Label(created.Status),
                        statusBadge = IncidentStatuses.BadgeClass(created.Status),
                        responsibleRole = created.ResponsibleRole,
                        latestUpdate = created.ResolutionRemarks ?? created.AdminDecisionNotes ?? created.InvestigationNotes ?? created.RequiredEmployeeAction ?? "Awaiting initial review.",
                        detailsUrl = Url.Page("Details", new { id = created.IncidentId })
                    }
                });
            }
        }

        TempData["Success"] = result.Message;
        return RedirectToPage(new { status = Status, pageNumber = 1 });
    }

    private async Task LoadListAndOptionsAsync(string userId, CancellationToken cancellationToken)
    {
        Results = await _incidents.ListForEmployeeAsync(userId, Status, PageNumber, PageSize, cancellationToken);
        if (PageNumber > Results.TotalPages && Results.TotalPages > 0)
        {
            PageNumber = Results.TotalPages;
            Results = await _incidents.ListForEmployeeAsync(userId, Status, PageNumber, PageSize, cancellationToken);
        }

        RecentLogins = await _loginActivity.GetRecentForEmployeeAsync(userId, 15, cancellationToken);
    }
}
