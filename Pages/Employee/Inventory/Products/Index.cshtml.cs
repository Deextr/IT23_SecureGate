using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using SecureGate1.Models;
using SecureGate1.Security;
using SecureGate1.Services;

namespace SecureGate1.Pages.Employee.Inventory.Products;

[Authorize(Policy = Policies.EmployeeOnly)]
public class IndexModel : PageModel
{
    private readonly InventoryService _inventory;
    private readonly SecurityPolicyOptions _policy;

    public IndexModel(InventoryService inventory, IOptions<SecurityPolicyOptions> policy)
    {
        _inventory = inventory;
        _policy = policy.Value;
    }

    public InventoryProductPage Results { get; private set; } = new();
    public IReadOnlyList<InventoryCategoryOption> Categories { get; private set; } = [];

    [BindProperty(SupportsGet = true)]
    public string? Search { get; set; }

    [BindProperty(SupportsGet = true)]
    public int? CategoryId { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? StockStatus { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? ArchiveFilter { get; set; } = "all";

    [BindProperty(SupportsGet = true)]
    public string? Sort { get; set; } = "recent";

    [BindProperty(SupportsGet = true)]
    public int PageNumber { get; set; } = 1;

    // Create Product form fields
    [BindProperty]
    public string CreateProductName { get; set; } = "";

    [BindProperty]
    public string? CreateCategorySelection { get; set; }

    [BindProperty]
    public string? CreateNewCategoryName { get; set; }

    [BindProperty]
    public string CreateBrand { get; set; } = "";

    [BindProperty]
    public string CreateModel { get; set; } = "";

    [BindProperty]
    public string? CreateSerialNumber { get; set; }

    [BindProperty]
    public int CreateInitialQuantity { get; set; }

    [BindProperty]
    public string CreateUnit { get; set; } = InventoryUnits.Unit;

    [BindProperty]
    public int CreateMinimumStockLevel { get; set; } = 5;

    [BindProperty]
    public string? CreateLocation { get; set; }

    [BindProperty]
    public string? CreateDescription { get; set; }

    [BindProperty]
    public string CreateIdempotencyKey { get; set; } = "";

    // Edit Product form fields
    [BindProperty]
    public long EditProductId { get; set; }

    [BindProperty]
    public string EditProductCodeDisplay { get; set; } = "";

    [BindProperty]
    public int EditCurrentQuantityDisplay { get; set; }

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

    public string? OpenModal { get; private set; }
    public string? CreateError { get; private set; }
    public string? EditError { get; private set; }
    public int PageSize => _policy.PageSize;
    public int RangeStart => Results.Total == 0 ? 0 : (PageNumber - 1) * PageSize + 1;
    public int RangeEnd => Results.Total == 0 ? 0 : Math.Min(Results.Total, PageNumber * PageSize);

    public bool HasActiveFilters =>
        !string.IsNullOrWhiteSpace(Search)
        || (CategoryId.HasValue && CategoryId.Value > 0)
        || !string.IsNullOrWhiteSpace(StockStatus)
        || (!string.IsNullOrWhiteSpace(ArchiveFilter) && !string.Equals(ArchiveFilter, "all", StringComparison.OrdinalIgnoreCase))
        || (!string.IsNullOrWhiteSpace(Sort) && !string.Equals(Sort, "recent", StringComparison.OrdinalIgnoreCase));

    public async Task OnGetAsync(string? create, CancellationToken cancellationToken)
    {
        ViewData["Title"] = "Products";
        NormalizeFilters();
        CreateIdempotencyKey = InventoryService.NewIdempotencyKey();
        await LoadDataAsync(cancellationToken);

        if (string.Equals(create, "open", StringComparison.OrdinalIgnoreCase))
            OpenModal = "create";
    }

    public async Task<IActionResult> OnGetProductDetailAsync(long productId, CancellationToken cancellationToken)
    {
        var detail = await _inventory.GetProductDetailAsync(productId, 20, cancellationToken);
        if (detail is null)
            return NotFound();

        return new JsonResult(new
        {
            productId = detail.Product.ProductId,
            unit = detail.Product.Unit,
            totalReceivedUnits = detail.TotalReceivedUnits,
            totalReleasedUnits = detail.TotalReleasedUnits,
            totalTransactions = detail.TotalTransactions,
            transactions = detail.RecentTransactions.Select(tx => new
            {
                transactionCode = tx.TransactionCode,
                transactionType = tx.TransactionType,
                typeLabel = tx.TransactionTypeLabel,
                typeBadge = tx.TransactionTypeBadgeClass,
                quantity = tx.Quantity,
                unit = tx.UnitSnapshot,
                quantityBefore = tx.QuantityBefore,
                quantityAfter = tx.QuantityAfter,
                transactionDate = tx.TransactionDate.ToString("MMM d, yyyy", CultureInfo.InvariantCulture),
                recordedAt = DisplayTime.Local(tx.RecordedAtUtc),
                processedByName = tx.ProcessedByName,
                detailsText = !string.IsNullOrWhiteSpace(tx.RecipientOrDepartment)
                    ? (!string.IsNullOrWhiteSpace(tx.Reason) ? $"{tx.RecipientOrDepartment} ({tx.Reason})" : tx.RecipientOrDepartment)
                    : !string.IsNullOrWhiteSpace(tx.ReferenceNumber)
                        ? $"Ref: {tx.ReferenceNumber}"
                        : !string.IsNullOrWhiteSpace(tx.Reason)
                            ? tx.Reason
                            : !string.IsNullOrWhiteSpace(tx.Remarks)
                                ? tx.Remarks
                                : "—"
            })
        });
    }

    public async Task<IActionResult> OnPostCreateAsync(CancellationToken cancellationToken)
    {
        ViewData["Title"] = "Products";
        NormalizeFilters();
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;

        int? selectedCategoryId = null;
        string? newCategoryName = null;
        if (string.Equals(CreateCategorySelection, "__new__", StringComparison.Ordinal))
        {
            newCategoryName = CreateNewCategoryName;
        }
        else if (int.TryParse(CreateCategorySelection, out var parsedId) && parsedId > 0)
        {
            selectedCategoryId = parsedId;
        }

        var result = await _inventory.CreateProductAsync(
            userId,
            new CreateProductInput
            {
                ProductName = CreateProductName,
                CategoryId = selectedCategoryId,
                NewCategoryName = newCategoryName,
                Brand = CreateBrand,
                Model = CreateModel,
                SerialNumber = CreateSerialNumber,
                InitialQuantity = CreateInitialQuantity,
                Unit = CreateUnit,
                MinimumStockLevel = CreateMinimumStockLevel,
                Location = CreateLocation,
                Description = CreateDescription,
                IdempotencyKey = CreateIdempotencyKey
            },
            cancellationToken);

        if (!result.Succeeded)
        {
            if (result.IsDuplicateSubmission)
            {
                TempData["Error"] = result.Message;
                return RedirectToCurrentFilters(1);
            }

            CreateError = result.Message;
            OpenModal = "create";
            if (string.IsNullOrWhiteSpace(CreateIdempotencyKey))
                CreateIdempotencyKey = InventoryService.NewIdempotencyKey();
            await LoadDataAsync(cancellationToken);
            return Page();
        }

        TempData["Success"] = result.Message;
        return RedirectToCurrentFilters(1);
    }

    public async Task<IActionResult> OnPostEditAsync(CancellationToken cancellationToken)
    {
        ViewData["Title"] = "Products";
        NormalizeFilters();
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
            EditError = result.Message;
            OpenModal = "edit";
            CreateIdempotencyKey = InventoryService.NewIdempotencyKey();
            await LoadDataAsync(cancellationToken);
            return Page();
        }

        TempData["Success"] = result.Message;
        return RedirectToCurrentFilters(PageNumber);
    }

    public async Task<IActionResult> OnPostToggleArchiveAsync(long productId, bool archive, CancellationToken cancellationToken)
    {
        NormalizeFilters();
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var result = await _inventory.SetArchiveStatusAsync(userId, productId, archive, cancellationToken);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Message;
        return RedirectToCurrentFilters(PageNumber);
    }

    private void NormalizeFilters()
    {
        PageNumber = Math.Max(1, PageNumber);
        if (string.Equals(ArchiveFilter, "archived", StringComparison.OrdinalIgnoreCase))
            ArchiveFilter = "inactive";
        if (string.IsNullOrWhiteSpace(ArchiveFilter) || ArchiveFilter is not ("all" or "active" or "inactive"))
            ArchiveFilter = "all";
        if (string.IsNullOrWhiteSpace(Sort) || Sort is not ("recent" or "name" or "stock_asc" or "stock_desc" or "updated"))
            Sort = "recent";
        if (!string.IsNullOrWhiteSpace(StockStatus) && !InventoryStockStatuses.ValidSet.Contains(StockStatus))
            StockStatus = null;
    }

    private async Task LoadDataAsync(CancellationToken cancellationToken)
    {
        Categories = await _inventory.ListCategoriesAsync(cancellationToken);
        Results = await _inventory.SearchProductsAsync(
            new InventoryProductQuery
            {
                Search = Search,
                CategoryId = CategoryId,
                StockStatus = StockStatus,
                ArchiveFilter = ArchiveFilter,
                Sort = Sort,
                Page = PageNumber,
                PageSize = PageSize
            },
            cancellationToken);

        if (PageNumber > Results.TotalPages && Results.TotalPages > 0)
        {
            PageNumber = Results.TotalPages;
            Results = await _inventory.SearchProductsAsync(
                new InventoryProductQuery
                {
                    Search = Search,
                    CategoryId = CategoryId,
                    StockStatus = StockStatus,
                    ArchiveFilter = ArchiveFilter,
                    Sort = Sort,
                    Page = PageNumber,
                    PageSize = PageSize
                },
                cancellationToken);
        }
    }

    private RedirectToPageResult RedirectToCurrentFilters(int page) =>
        RedirectToPage(new
        {
            search = Search,
            categoryId = CategoryId,
            stockStatus = StockStatus,
            archiveFilter = ArchiveFilter,
            sort = Sort,
            pageNumber = page
        });
}
