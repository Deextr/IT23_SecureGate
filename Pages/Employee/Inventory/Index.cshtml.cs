using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SecureGate1.Security;
using SecureGate1.Services;

namespace SecureGate1.Pages.Employee.Inventory;

[Authorize(Policy = Policies.EmployeeOnly)]
public class IndexModel : PageModel
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly InventoryService _inventory;

    public IndexModel(InventoryService inventory)
    {
        _inventory = inventory;
    }

    public InventoryDashboardDto Dashboard { get; private set; } = new();
    public string ChartPayloadJson { get; private set; } = "{}";

    public async Task OnGetAsync(string? preset, DateOnly? from, DateOnly? to, CancellationToken cancellationToken)
    {
        ViewData["Title"] = "Dashboard";
        Dashboard = await _inventory.GetDashboardAsync(preset, from, to, cancellationToken);
        ChartPayloadJson = JsonSerializer.Serialize(BuildChartPayload(Dashboard), JsonOptions);
    }

    public async Task<IActionResult> OnGetRefreshAsync(string? preset, DateOnly? from, DateOnly? to, CancellationToken cancellationToken)
    {
        try
        {
            var data = await _inventory.GetDashboardAsync(preset, from, to, cancellationToken);
            return new JsonResult(BuildChartPayload(data), JsonOptions);
        }
        catch (Exception)
        {
            return new JsonResult(new { error = "Inventory trend data could not be loaded." }, JsonOptions)
            {
                StatusCode = StatusCodes.Status500InternalServerError
            };
        }
    }

    private static object BuildChartPayload(InventoryDashboardDto d) => new
    {
        preset = d.Preset,
        from = d.From,
        to = d.To,
        rangeLabel = d.RangeLabel,
        error = d.RangeError,
        grouping = d.MovementTrend.Grouping,
        labels = d.MovementTrend.Labels,
        tooltipLabels = d.MovementTrend.TooltipLabels,
        stockInValues = d.MovementTrend.StockInValues,
        stockOutValues = d.MovementTrend.StockOutValues,
        totalStockIn = d.MovementTrend.TotalStockIn,
        totalStockOut = d.MovementTrend.TotalStockOut,
        transactionsInRange = d.MovementTrend.TransactionsInRange,
        productsAddedInRange = d.ProductsAddedInRange,
        reversalsInRange = d.ReversalsInRange,
        hasData = d.MovementTrend.HasData
    };
}
