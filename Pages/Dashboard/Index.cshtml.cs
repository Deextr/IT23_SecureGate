using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SecureGate1.Services;

namespace SecureGate1.Pages.Dashboard;

public class IndexModel : PageModel
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly DashboardService _dashboard;

    public IndexModel(DashboardService dashboard)
    {
        _dashboard = dashboard;
    }

    public DashboardPayload Payload { get; private set; } = new();
    public DashboardKind Kind { get; private set; }
    public string PayloadJson { get; private set; } = "{}";

    public async Task<IActionResult> OnGetAsync(string? preset, DateOnly? from, DateOnly? to, CancellationToken cancellationToken)
    {
        Kind = _dashboard.KindFor(User);
        if (Kind == DashboardKind.Employee)
        {
            var profile = Request.Query["profile"].ToString();
            return RedirectToPage("/Employee/Inventory/Index", new
            {
                preset,
                from = from?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                to = to?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                profile = string.IsNullOrEmpty(profile) ? null : profile
            });
        }

        Payload = await _dashboard.GetAsync(User, preset, from, to, cancellationToken);
        PayloadJson = JsonSerializer.Serialize(Payload, JsonOptions);
        ViewData["Title"] = "Dashboard";
        return Page();
    }

    public async Task<IActionResult> OnGetRefreshAsync(string? preset, DateOnly? from, DateOnly? to, CancellationToken cancellationToken)
    {
        try
        {
            var payload = await _dashboard.GetAsync(User, preset, from, to, cancellationToken);
            return new JsonResult(payload, JsonOptions);
        }
        catch (Exception)
        {
            return new JsonResult(new DashboardPayload { Error = "Dashboard data could not be loaded." }, JsonOptions)
            {
                StatusCode = StatusCodes.Status500InternalServerError
            };
        }
    }
}
