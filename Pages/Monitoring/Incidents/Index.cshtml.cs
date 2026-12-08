using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using SecureGate1.Models;
using SecureGate1.Security;
using SecureGate1.Services;

namespace SecureGate1.Pages.Monitoring.Incidents;

public class IndexModel : PageModel
{
    private readonly IncidentService _incidents;
    private readonly SecurityPolicyOptions _policy;

    public IndexModel(IncidentService incidents, IOptions<SecurityPolicyOptions> policy)
    {
        _incidents = incidents;
        _policy = policy.Value;
    }

    public IncidentPage Results { get; private set; } = new();

    [BindProperty(SupportsGet = true)]
    public string? Search { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Status { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Category { get; set; }

    [BindProperty(SupportsGet = true)]
    public bool EscalatedOnly { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? From { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? To { get; set; }

    [BindProperty(SupportsGet = true)]
    public int PageNumber { get; set; } = 1;

    public int PageSize => _policy.PageSize;
    public string? DateError { get; private set; }
    public bool HasActiveFilters =>
        !string.IsNullOrWhiteSpace(Search)
        || !string.IsNullOrWhiteSpace(Status)
        || !string.IsNullOrWhiteSpace(Category)
        || EscalatedOnly
        || !string.IsNullOrWhiteSpace(From)
        || !string.IsNullOrWhiteSpace(To)
        || PageNumber > 1;
    public int RangeStart => Results.Total == 0 ? 0 : (PageNumber - 1) * PageSize + 1;
    public int RangeEnd => Results.Total == 0 ? 0 : Math.Min(Results.Total, PageNumber * PageSize);

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        PageNumber = Math.Max(1, PageNumber);
        if (!TryParseDateFilters(out var fromUtc, out var toExclusiveUtc))
            return;

        var query = new IncidentQuery
        {
            Search = Search,
            Status = Status,
            Category = Category,
            EscalatedOnly = EscalatedOnly,
            FromUtc = fromUtc,
            ToUtcExclusive = toExclusiveUtc,
            Page = PageNumber,
            PageSize = PageSize
        };

        Results = await _incidents.SearchForMonitoringAsync(query, cancellationToken);
        if (PageNumber > Results.TotalPages && Results.TotalPages > 0)
        {
            PageNumber = Results.TotalPages;
            Results = await _incidents.SearchForMonitoringAsync(new IncidentQuery
            {
                Search = Search,
                Status = Status,
                Category = Category,
                EscalatedOnly = EscalatedOnly,
                FromUtc = fromUtc,
                ToUtcExclusive = toExclusiveUtc,
                Page = PageNumber,
                PageSize = PageSize
            }, cancellationToken);
        }
    }

    private bool TryParseDateFilters(out DateTime? fromUtc, out DateTime? toExclusiveUtc)
    {
        fromUtc = null;
        toExclusiveUtc = null;
        DateOnly? from = null;
        DateOnly? to = null;

        if (!string.IsNullOrWhiteSpace(From))
        {
            if (!DateOnly.TryParse(From, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedFrom))
            {
                DateError = "From date is not valid.";
                return false;
            }
            from = parsedFrom;
        }

        if (!string.IsNullOrWhiteSpace(To))
        {
            if (!DateOnly.TryParse(To, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedTo))
            {
                DateError = "To date is not valid.";
                return false;
            }
            to = parsedTo;
        }

        if (from.HasValue && to.HasValue && to.Value < from.Value)
        {
            DateError = "To date must be on or after the from date.";
            return false;
        }

        var tz = TimeZoneInfo.Local;
        if (from.HasValue)
        {
            var startLocal = DateTime.SpecifyKind(from.Value.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified);
            fromUtc = TimeZoneInfo.ConvertTimeToUtc(startLocal, tz);
        }
        if (to.HasValue)
        {
            var endLocal = DateTime.SpecifyKind(to.Value.AddDays(1).ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified);
            toExclusiveUtc = TimeZoneInfo.ConvertTimeToUtc(endLocal, tz);
        }

        return true;
    }
}

