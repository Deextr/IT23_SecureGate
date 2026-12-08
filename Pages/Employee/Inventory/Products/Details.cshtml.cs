using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SecureGate1.Models;
using SecureGate1.Security;
using SecureGate1.Services;

namespace SecureGate1.Pages.Employee.Inventory.Products;

[Authorize(Policy = Policies.EmployeeOnly)]
public class DetailsModel : PageModel
{
    private readonly InventoryService _inventory;

    public DetailsModel(InventoryService inventory)
    {
        _inventory = inventory;
    }

    public InventoryProductDetail? Detail { get; private set; }
    public IReadOnlyList<InventoryCategoryOption> Categories { get; private set; } = [];
    public string? OpenModal { get; private set; }
    public string? EditError { get; private set; }

    [BindProperty]
    public long EditProductId { get; set; }

    [BindProperty]
    public string EditRowVersionBase64 { get; set; } = "";

    [BindProperty]
    public string EditProductName { get; set; } = "";

    [BindProperty]
    public string? EditCategorySelection { get; set; }

    [BindProperty]
    public string? EditNewCategoryName { get; set; }

    [BindProperty]
    public string EditBrand { get; set; } = "";

    [BindProperty]
    public string EditModel { get; set; } = "";

    [BindProperty]
    public string? EditSerialNumber { get; set; }

    [BindProperty]
    public string EditUnit { get; set; } = InventoryUnits.Unit;

    [BindProperty]
    public int EditMinimumStockLevel { get; set; } = 5;

    [BindProperty]
    public string? EditLocation { get; set; }

    [BindProperty]
    public string? EditDescription { get; set; }

    public async Task<IActionResult> OnGetAsync(long id, CancellationToken cancellationToken)
    {
        Detail = await _inventory.GetProductDetailAsync(id, 25, cancellationToken);
        if (Detail is null)
            return NotFound();

        Categories = await _inventory.ListCategoriesAsync(cancellationToken);
        PopulateEditFields(Detail.Product);
        ViewData["Title"] = Detail.Product.ProductName;
        return Page();
    }

    public async Task<IActionResult> OnPostEditAsync(CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;

        int? selectedCategoryId = null;
        string? newCategoryName = null;
        if (string.Equals(EditCategorySelection, "__new__", StringComparison.Ordinal))
        {
            newCategoryName = EditNewCategoryName;
        }
        else if (int.TryParse(EditCategorySelection, out var parsedId) && parsedId > 0)
        {
            selectedCategoryId = parsedId;
        }

        var result = await _inventory.UpdateProductAsync(
            userId,
            new UpdateProductInput
            {
                ProductId = EditProductId,
                ProductName = EditProductName,
                CategoryId = selectedCategoryId,
                NewCategoryName = newCategoryName,
                Brand = EditBrand,
                Model = EditModel,
                SerialNumber = EditSerialNumber,
                Unit = EditUnit,
                MinimumStockLevel = EditMinimumStockLevel,
                Location = EditLocation,
                Description = EditDescription,
                RowVersionBase64 = EditRowVersionBase64
            },
            cancellationToken);

        if (!result.Succeeded)
        {
            Detail = await _inventory.GetProductDetailAsync(EditProductId, 25, cancellationToken);
            if (Detail is null)
                return NotFound();

            Categories = await _inventory.ListCategoriesAsync(cancellationToken);
            EditError = result.Message;
            OpenModal = "edit";
            ViewData["Title"] = Detail.Product.ProductName;
            return Page();
        }

        TempData["Success"] = result.Message;
        return RedirectToPage(new { id = EditProductId });
    }

    public async Task<IActionResult> OnPostToggleArchiveAsync(long id, bool archive, CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var result = await _inventory.SetArchiveStatusAsync(userId, id, archive, cancellationToken);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Message;
        return RedirectToPage(new { id });
    }

    private void PopulateEditFields(InventoryProductListItem p)
    {
        EditProductId = p.ProductId;
        EditRowVersionBase64 = p.RowVersionBase64;
        EditProductName = p.ProductName;
        EditCategorySelection = p.CategoryId.ToString(CultureInfo.InvariantCulture);
        EditBrand = p.Brand;
        EditModel = p.Model;
        EditSerialNumber = p.SerialNumber;
        EditUnit = p.Unit;
        EditMinimumStockLevel = p.MinimumStockLevel;
        EditLocation = p.Location;
        EditDescription = p.Description;
    }
}
