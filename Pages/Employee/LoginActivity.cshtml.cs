using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using SecureGate1.Security;
using SecureGate1.Services;

namespace SecureGate1.Pages.Employee;

public class LoginActivityModel : PageModel
{
    private readonly LoginActivityService _loginActivity;
    private readonly SecurityPolicyOptions _policy;

    public LoginActivityModel(LoginActivityService loginActivity, IOptions<SecurityPolicyOptions> policy)
    {
        _loginActivity = loginActivity;
        _policy = policy.Value;
    }

    public LoginActivityPage Results { get; private set; } = new();

    [BindProperty(SupportsGet = true)]
    public string? From { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? To { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Status { get; set; }

    [BindProperty(SupportsGet = true)]
    public int PageNumber { get; set; } = 1;

    public int PageSize => _policy.PageSize;
    public string? DateError { get; private set; }
    public bool HasActiveFilters =>
        !string.IsNullOrWhiteSpace(From)
        || !string.IsNullOrWhiteSpace(To)
        || !string.IsNullOrWhiteSpace(Status)
        || PageNumber > 1;
    public int RangeStart => Results.Total == 0 ? 0 : (PageNumber - 1) * PageSize + 1;
    public int RangeEnd => Results.Total == 0 ? 0 : Math.Min(Results.Total, PageNumber * PageSize);

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        PageNumber = Math.Max(1, PageNumber);
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;

        if (!TryParseDateFilters(out var fromUtc, out var toExclusiveUtc))
            return;

        Results = await _loginActivity.SearchForEmployeeAsync(
            userId,
            fromUtc,
            toExclusiveUtc,
            Status,
            PageNumber,
            PageSize,
            cancellationToken);

        if (PageNumber > Results.TotalPages && Results.TotalPages > 0)
        {
            PageNumber = Results.TotalPages;
            Results = await _loginActivity.SearchForEmployeeAsync(
                userId,
                fromUtc,
                toExclusiveUtc,
                Status,
                PageNumber,
                PageSize,
                cancellationToken);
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

