using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using SecureGate1.Models;
using SecureGate1.Security;
using SecureGate1.Services;

namespace SecureGate1.Pages.Employee.Inventory;

[Authorize(Policy = Policies.EmployeeOnly)]
public class TransactionsModel : PageModel
{
    private readonly InventoryService _inventory;
    private readonly UserManager<ApplicationUser> _users;
    private readonly TimeProvider _time;
    private readonly SecurityPolicyOptions _policy;

    public TransactionsModel(
        InventoryService inventory,
        UserManager<ApplicationUser> users,
        TimeProvider time,
        IOptions<SecurityPolicyOptions> policy)
    {
        _inventory = inventory;
        _users = users;
        _time = time;
        _policy = policy.Value;
    }

    public InventoryTransactionPage Results { get; private set; } = new();
    public IReadOnlyList<InventoryCategoryOption> Categories { get; private set; } = [];
    public IReadOnlyList<InventoryProductSelectOption> ActiveProducts { get; private set; } = [];
    public string ProcessedByDisplay { get; private set; } = "";
    public string MaxDateIso { get; private set; } = "";
    public string? DateError { get; private set; }
    public string? OpenModal { get; private set; }
    public string? StockInError { get; private set; }
    public string? StockOutError { get; private set; }

    [BindProperty(SupportsGet = true)]
    public string? Search { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? TransactionType { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? CategoryName { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? From { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? To { get; set; }

    [BindProperty(SupportsGet = true)]
    public int PageNumber { get; set; } = 1;

    // Stock In Modal Fields
    [BindProperty]
    public long StockInProductId { get; set; }

    [BindProperty]
    public int StockInQuantity { get; set; } = 1;

    [BindProperty]
    public string StockInTransactionDate { get; set; } = "";

    [BindProperty]
    public string? StockInReferenceNumber { get; set; }

    [BindProperty]
    public string? StockInRemarks { get; set; }

    [BindProperty]
    public string StockInIdempotencyKey { get; set; } = "";

    // Stock Out Modal Fields
    [BindProperty]
    public long StockOutProductId { get; set; }

    [BindProperty]
    public int StockOutQuantity { get; set; } = 1;

    [BindProperty]
    public string StockOutTransactionDate { get; set; } = "";

    [BindProperty]
    public string? StockOutRecipientOrDepartment { get; set; }

    [BindProperty]
    public string StockOutReason { get; set; } = StockOutReasons.EmployeeIssuance;

    [BindProperty]
    public string? StockOutRemarks { get; set; }

    [BindProperty]
    public string StockOutIdempotencyKey { get; set; } = "";

    public int PageSize => _policy.PageSize;
    public int RangeStart => Results.Total == 0 ? 0 : (PageNumber - 1) * PageSize + 1;
    public int RangeEnd => Results.Total == 0 ? 0 : Math.Min(Results.Total, PageNumber * PageSize);

    public bool HasActiveFilters =>
        !string.IsNullOrWhiteSpace(Search)
        || !string.IsNullOrWhiteSpace(TransactionType)
        || !string.IsNullOrWhiteSpace(CategoryName)
        || !string.IsNullOrWhiteSpace(From)
        || !string.IsNullOrWhiteSpace(To);

    public async Task OnGetAsync(string? modal, long? productId, CancellationToken cancellationToken)
    {
        InitializeModalDefaults();
        await LoadPageDataAsync(cancellationToken);

        if (string.Equals(modal, "stock-in", StringComparison.OrdinalIgnoreCase))
        {
            OpenModal = "stock-in";
            if (productId.HasValue && productId.Value > 0)
                StockInProductId = productId.Value;
        }
        else if (string.Equals(modal, "stock-out", StringComparison.OrdinalIgnoreCase))
        {
            OpenModal = "stock-out";
            if (productId.HasValue && productId.Value > 0)
                StockOutProductId = productId.Value;
        }
    }

    public async Task<IActionResult> OnPostStockInAsync(CancellationToken cancellationToken)
    {
        var isFetch = IsFetchRequest();
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        InitializeModalDefaults(preserveBoundModalValues: true);

        if (!DateOnly.TryParseExact(StockInTransactionDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDate))
        {
            const string dateMsg = "Enter a valid transaction date.";
            if (isFetch)
                return BadRequest(new { ok = false, isDuplicate = false, message = dateMsg });

            StockInError = dateMsg;
            OpenModal = "stock-in";
            await LoadPageDataAsync(cancellationToken);
            return Page();
        }

        var result = await _inventory.RecordStockInAsync(
            userId,
            new StockInInput
            {
                ProductId = StockInProductId,
                Quantity = StockInQuantity,
                TransactionDate = parsedDate,
                ReferenceNumber = StockInReferenceNumber,
                Remarks = StockInRemarks,
                IdempotencyKey = StockInIdempotencyKey
            },
            cancellationToken);

        if (!result.Succeeded)
        {
            if (isFetch)
            {
                if (result.IsDuplicateSubmission)
                {
                    return new ConflictObjectResult(new
                    {
                        ok = false,
                        isDuplicate = true,
                        message = result.Message,
                        nextIdempotencyKey = InventoryService.NewIdempotencyKey()
                    });
                }

                return BadRequest(new { ok = false, isDuplicate = false, message = result.Message });
            }

            if (result.IsDuplicateSubmission)
            {
                TempData["Error"] = result.Message;
                return RedirectToFilters(PageNumber);
            }

            StockInError = result.Message;
            OpenModal = "stock-in";
            await LoadPageDataAsync(cancellationToken);
            return Page();
        }

        if (isFetch)
        {
            var updatedProduct = (await _inventory.ListActiveProductOptionsAsync(cancellationToken))
                .FirstOrDefault(p => p.ProductId == StockInProductId);
            return new JsonResult(new
            {
                ok = true,
                message = result.Message,
                transactionId = result.TransactionId,
                transactionCode = result.TransactionCode,
                nextIdempotencyKey = InventoryService.NewIdempotencyKey(),
                productOption = updatedProduct is null ? null : MapProductOptionPayload(updatedProduct)
            });
        }

        TempData["Success"] = result.Message;
        return RedirectToFilters(1);
    }

    public async Task<IActionResult> OnPostStockOutAsync(CancellationToken cancellationToken)
    {
        var isFetch = IsFetchRequest();
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        InitializeModalDefaults(preserveBoundModalValues: true);

        if (!DateOnly.TryParseExact(StockOutTransactionDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDate))
        {
            const string dateMsg = "Enter a valid transaction date.";
            if (isFetch)
                return BadRequest(new { ok = false, isDuplicate = false, message = dateMsg });

            StockOutError = dateMsg;
            OpenModal = "stock-out";
            await LoadPageDataAsync(cancellationToken);
            return Page();
        }

        var result = await _inventory.RecordStockOutAsync(
            userId,
            new StockOutInput
            {
                ProductId = StockOutProductId,
                Quantity = StockOutQuantity,
                TransactionDate = parsedDate,
                RecipientOrDepartment = StockOutRecipientOrDepartment,
                Reason = StockOutReason,
                Remarks = StockOutRemarks,
                IdempotencyKey = StockOutIdempotencyKey
            },
            cancellationToken);

        if (!result.Succeeded)
        {
            if (isFetch)
            {
                if (result.IsDuplicateSubmission)
                {
                    return new ConflictObjectResult(new
                    {
                        ok = false,
                        isDuplicate = true,
                        message = result.Message,
                        nextIdempotencyKey = InventoryService.NewIdempotencyKey()
                    });
                }

                return BadRequest(new { ok = false, isDuplicate = false, message = result.Message });
            }

            if (result.IsDuplicateSubmission)
            {
                TempData["Error"] = result.Message;
                return RedirectToFilters(PageNumber);
            }

            StockOutError = result.Message;
            OpenModal = "stock-out";
            await LoadPageDataAsync(cancellationToken);
            return Page();
        }

        if (isFetch)
        {
            var updatedProduct = (await _inventory.ListActiveProductOptionsAsync(cancellationToken))
                .FirstOrDefault(p => p.ProductId == StockOutProductId);
            return new JsonResult(new
            {
                ok = true,
                message = result.Message,
                transactionId = result.TransactionId,
                transactionCode = result.TransactionCode,
                nextIdempotencyKey = InventoryService.NewIdempotencyKey(),
                productOption = updatedProduct is null ? null : MapProductOptionPayload(updatedProduct)
            });
        }

        TempData["Success"] = result.Message;
        return RedirectToFilters(1);
    }

    private void InitializeModalDefaults(bool preserveBoundModalValues = false)
    {
        MaxDateIso = DateOnly.FromDateTime(_time.GetUtcNow().UtcDateTime.ToLocalTime())
            .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        if (!preserveBoundModalValues || string.IsNullOrWhiteSpace(StockInTransactionDate))
            StockInTransactionDate = MaxDateIso;
        if (!preserveBoundModalValues || string.IsNullOrWhiteSpace(StockOutTransactionDate))
            StockOutTransactionDate = MaxDateIso;
        if (string.IsNullOrWhiteSpace(StockInIdempotencyKey))
            StockInIdempotencyKey = InventoryService.NewIdempotencyKey();
        if (string.IsNullOrWhiteSpace(StockOutIdempotencyKey))
            StockOutIdempotencyKey = InventoryService.NewIdempotencyKey();
        if (StockInQuantity <= 0 && !preserveBoundModalValues)
            StockInQuantity = 1;
        if (StockOutQuantity <= 0 && !preserveBoundModalValues)
            StockOutQuantity = 1;
    }

    private async Task LoadPageDataAsync(CancellationToken cancellationToken)
    {
        ViewData["Title"] = "Transaction History";
        DateError = null;
        PageNumber = Math.Max(1, PageNumber);

        if (!string.IsNullOrWhiteSpace(TransactionType) && !InventoryTransactionTypes.ValidSet.Contains(TransactionType))
            TransactionType = null;

        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!string.IsNullOrEmpty(userId))
        {
            var user = await _users.FindByIdAsync(userId);
            if (user is not null)
            {
                ProcessedByDisplay = string.IsNullOrWhiteSpace(user.Email)
                    ? user.DisplayName
                    : $"{user.DisplayName} ({user.Email})";
            }
        }
        if (string.IsNullOrWhiteSpace(ProcessedByDisplay))
            ProcessedByDisplay = User.Identity?.Name ?? "Authenticated Employee";

        Categories = await _inventory.ListCategoriesAsync(cancellationToken);
        ActiveProducts = await _inventory.ListActiveProductOptionsAsync(cancellationToken);

        DateOnly? fromDate = null;
        DateOnly? toDate = null;

        if (!string.IsNullOrWhiteSpace(From))
        {
            if (DateOnly.TryParseExact(From, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedFrom))
                fromDate = parsedFrom;
            else
                DateError = "Enter a valid start date.";
        }

        if (DateError is null && !string.IsNullOrWhiteSpace(To))
        {
            if (DateOnly.TryParseExact(To, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedTo))
                toDate = parsedTo;
            else
                DateError = "Enter a valid end date.";
        }

        if (DateError is null && fromDate.HasValue && toDate.HasValue && fromDate.Value > toDate.Value)
            DateError = "End date must be on or after the start date.";

        if (DateError is not null)
        {
            Results = new InventoryTransactionPage { Page = 1, PageSize = PageSize };
            return;
        }

        var query = new InventoryTransactionQuery
        {
            Search = Search,
            TransactionType = TransactionType,
            CategoryName = CategoryName,
            FromDate = fromDate,
            ToDate = toDate,
            Page = PageNumber,
            PageSize = PageSize
        };

        Results = await _inventory.SearchTransactionsAsync(query, cancellationToken);
        if (PageNumber > Results.TotalPages && Results.TotalPages > 0)
        {
            PageNumber = Results.TotalPages;
            Results = await _inventory.SearchTransactionsAsync(
                new InventoryTransactionQuery
                {
                    Search = Search,
                    TransactionType = TransactionType,
                    CategoryName = CategoryName,
                    FromDate = fromDate,
                    ToDate = toDate,
                    Page = PageNumber,
                    PageSize = PageSize
                },
                cancellationToken);
        }
    }

    private bool IsFetchRequest() =>
        string.Equals(Request.Headers["X-Requested-With"], "fetch", StringComparison.OrdinalIgnoreCase);

    private RedirectToPageResult RedirectToFilters(int page) =>
        RedirectToPage(new
        {
            search = Search,
            transactionType = TransactionType,
            categoryName = CategoryName,
            from = From,
            to = To,
            pageNumber = page
        });

    private static object MapProductOptionPayload(InventoryProductSelectOption p) => new
    {
        productId = p.ProductId,
        productCode = p.ProductCode,
        productName = p.ProductName,
        categoryName = p.CategoryName,
        brand = p.Brand,
        model = p.Model,
        quantity = p.Quantity,
        minimumStockLevel = p.MinimumStockLevel,
        unit = p.Unit,
        stockStatusLabel = p.StockStatusLabel,
        stockStatusBadgeClass = p.StockStatusBadgeClass
    };
}
