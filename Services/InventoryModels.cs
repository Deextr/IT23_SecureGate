using SecureGate1.Models;

namespace SecureGate1.Services;

public sealed class InventoryCategoryOption
{
    public int CategoryId { get; init; }
    public string Name { get; init; } = "";
    public string? Description { get; init; }
    public int ActiveProductCount { get; init; }
}

public sealed class InventoryProductQuery
{
    public string? Search { get; init; }
    public int? CategoryId { get; init; }
    public string? StockStatus { get; init; }
    public string? ArchiveFilter { get; init; } = "active";
    public string? Sort { get; init; } = "recent";
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 10;
}

public sealed class InventoryProductListItem
{
    public long ProductId { get; init; }
    public string ProductCode { get; init; } = "";
    public string ProductName { get; init; } = "";
    public int CategoryId { get; init; }
    public string CategoryName { get; init; } = "";
    public string Brand { get; init; } = "";
    public string Model { get; init; } = "";
    public string? Description { get; init; }
    public string? SerialNumber { get; init; }
    public int Quantity { get; init; }
    public string Unit { get; init; } = InventoryUnits.Unit;
    public int MinimumStockLevel { get; init; }
    public string? Location { get; init; }
    public bool IsArchived { get; init; }
    public DateTime? ArchivedAtUtc { get; init; }
    public string? ArchivedByName { get; init; }
    public DateTime CreatedAtUtc { get; init; }
    public string CreatedByName { get; init; } = "";
    public DateTime UpdatedAtUtc { get; init; }
    public string LastUpdatedByName { get; init; } = "";
    public int TransactionCount { get; init; }
    public string RowVersionBase64 { get; init; } = "";

    public string StockStatus => InventoryStockStatuses.Compute(Quantity, MinimumStockLevel);
    public string StockStatusLabel => InventoryStockStatuses.Label(StockStatus);
    public string StockStatusBadgeClass => InventoryStockStatuses.BadgeClass(StockStatus);
}

public sealed class InventoryProductPage
{
    public IReadOnlyList<InventoryProductListItem> Items { get; init; } = [];
    public int Total { get; init; }
    public int Page { get; init; }
    public int PageSize { get; init; }
    public int TotalPages => Math.Max(1, (int)Math.Ceiling(Total / (double)PageSize));
}

public sealed class InventoryProductDetail
{
    public InventoryProductListItem Product { get; init; } = null!;
    public long TotalReceivedUnits { get; init; }
    public long TotalReleasedUnits { get; init; }
    public int TotalTransactions { get; init; }
    public IReadOnlyList<InventoryTransactionItem> RecentTransactions { get; init; } = [];
}

public sealed class InventoryProductSelectOption
{
    public long ProductId { get; init; }
    public string ProductCode { get; init; } = "";
    public string ProductName { get; init; } = "";
    public string CategoryName { get; init; } = "";
    public string Brand { get; init; } = "";
    public string Model { get; init; } = "";
    public int Quantity { get; init; }
    public string Unit { get; init; } = InventoryUnits.Unit;
    public int MinimumStockLevel { get; init; }
    public string? Location { get; init; }

    public string StockStatus => InventoryStockStatuses.Compute(Quantity, MinimumStockLevel);
    public string StockStatusLabel => InventoryStockStatuses.Label(StockStatus);
    public string StockStatusBadgeClass => InventoryStockStatuses.BadgeClass(StockStatus);
}

public sealed class CreateProductInput
{
    public string? ProductCode { get; init; }
    public string ProductName { get; init; } = "";
    public int? CategoryId { get; init; }
    public string? NewCategoryName { get; init; }
    public string Brand { get; init; } = "";
    public string Model { get; init; } = "";
    public string? Description { get; init; }
    public string? SerialNumber { get; init; }
    public int InitialQuantity { get; init; }
    public string Unit { get; init; } = InventoryUnits.Unit;
    public int MinimumStockLevel { get; init; } = 5;
    public string? Location { get; init; }
    public string? IdempotencyKey { get; init; }
}

public sealed class UpdateProductInput
{
    public long ProductId { get; init; }
    public string ProductName { get; init; } = "";
    public int? CategoryId { get; init; }
    public string? NewCategoryName { get; init; }
    public string Brand { get; init; } = "";
    public string Model { get; init; } = "";
    public string? Description { get; init; }
    public string? SerialNumber { get; init; }
    public string Unit { get; init; } = InventoryUnits.Unit;
    public int MinimumStockLevel { get; init; } = 5;
    public string? Location { get; init; }
    public string? RowVersionBase64 { get; init; }
}

public sealed class StockInInput
{
    public long ProductId { get; init; }
    public int Quantity { get; init; }
    public DateOnly TransactionDate { get; init; }
    public string? ReferenceNumber { get; init; }
    public string? Remarks { get; init; }
    public string? IdempotencyKey { get; init; }
}

public sealed class StockOutInput
{
    public long ProductId { get; init; }
    public int Quantity { get; init; }
    public DateOnly TransactionDate { get; init; }
    public string? RecipientOrDepartment { get; init; }
    public string Reason { get; init; } = "";
    public string? Remarks { get; init; }
    public string? IdempotencyKey { get; init; }
}

public sealed class ReverseTransactionInput
{
    public long OriginalTransactionId { get; init; }
    public string Remarks { get; init; } = "";
    public string? IdempotencyKey { get; init; }
}

public sealed class InventoryTransactionQuery
{
    public string? Search { get; init; }
    public string? TransactionType { get; init; }
    public string? CategoryName { get; init; }
    public long? ProductId { get; init; }
    public DateOnly? FromDate { get; init; }
    public DateOnly? ToDate { get; init; }
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 10;
}

public sealed class InventoryTransactionItem
{
    public long TransactionId { get; init; }
    public string TransactionCode { get; init; } = "";
    public long ProductId { get; init; }
    public string ProductCodeSnapshot { get; init; } = "";
    public string ProductNameSnapshot { get; init; } = "";
    public string CategoryNameSnapshot { get; init; } = "";
    public string UnitSnapshot { get; init; } = InventoryUnits.Unit;
    public bool ProductIsArchived { get; init; }
    public string TransactionType { get; init; } = "";
    public int Quantity { get; init; }
    public int QuantityBefore { get; init; }
    public int QuantityAfter { get; init; }
    public DateOnly TransactionDate { get; init; }
    public string? ReferenceNumber { get; init; }
    public string? RecipientOrDepartment { get; init; }
    public string? Reason { get; init; }
    public string? Remarks { get; init; }
    public string ProcessedByUserId { get; init; } = "";
    public string ProcessedByName { get; init; } = "";
    public bool IsReversal { get; init; }
    public long? ReversedTransactionId { get; init; }
    public string? ReversedTransactionCode { get; init; }
    public long? ReversalTransactionId { get; init; }
    public string? ReversalTransactionCode { get; init; }
    public DateTime RecordedAtUtc { get; init; }

    public string TransactionTypeLabel => InventoryTransactionTypes.Label(TransactionType);
    public string TransactionTypeBadgeClass => InventoryTransactionTypes.BadgeClass(TransactionType);
    public bool IsReversed => ReversalTransactionId.HasValue;
    public bool CanReverse => !IsReversal && !IsReversed && !ProductIsArchived;
}

public sealed class InventoryTransactionPage
{
    public IReadOnlyList<InventoryTransactionItem> Items { get; init; } = [];
    public int Total { get; init; }
    public int Page { get; init; }
    public int PageSize { get; init; }
    public int TotalPages => Math.Max(1, (int)Math.Ceiling(Total / (double)PageSize));
}

public sealed class InventoryActivityTrendSeries
{
    public string Grouping { get; init; } = "daily";
    public IReadOnlyList<string> Labels { get; init; } = [];
    public IReadOnlyList<string> TooltipLabels { get; init; } = [];
    public IReadOnlyList<long> StockInValues { get; init; } = [];
    public IReadOnlyList<long> StockOutValues { get; init; } = [];
    public long TotalStockIn { get; init; }
    public long TotalStockOut { get; init; }
    public int TransactionsInRange { get; init; }
    public bool HasData => TotalStockIn > 0 || TotalStockOut > 0;
}

public sealed class InventoryDashboardDto
{
    public int TotalProducts { get; init; }
    public int ArchivedProducts { get; init; }
    public int ActiveCategoriesWithProducts { get; init; }
    public long TotalStock { get; init; }
    public int InStockCount { get; init; }
    public int LowStockCount { get; init; }
    public int OutOfStockCount { get; init; }
    public int TransactionsLast7Days { get; init; }
    public long UnitsInLast7Days { get; init; }
    public long UnitsOutLast7Days { get; init; }
    public int TransactionsLast30Days { get; init; }
    public int TotalTransactions { get; init; }
    public int ReversalsLast30Days { get; init; }
    public int ProductsAddedInRange { get; init; }
    public int ReversalsInRange { get; init; }
    public string Preset { get; init; } = DashboardPresets.Last7Days;
    public string From { get; init; } = "";
    public string To { get; init; } = "";
    public string RangeLabel { get; init; } = "";
    public string? RangeError { get; init; }
    public InventoryActivityTrendSeries MovementTrend { get; init; } = new();
    public IReadOnlyList<InventoryProductListItem> RecentlyAddedProducts { get; init; } = [];
    public IReadOnlyList<InventoryTransactionItem> RecentTransactions { get; init; } = [];
    public IReadOnlyList<InventoryProductListItem> LowStockAlerts { get; init; } = [];
}

public sealed class InventoryProductResult : ServiceResult
{
    public long? ProductId { get; init; }
    public string? ProductCode { get; init; }
    public bool IsDuplicateSubmission { get; init; }

    public static InventoryProductResult Success(long productId, string productCode, string message) =>
        new() { Succeeded = true, ProductId = productId, ProductCode = productCode, Message = message };

    public static new InventoryProductResult Fail(string message) =>
        new() { Succeeded = false, Message = message };

    public static InventoryProductResult Duplicate(string message, long? productId = null, string? productCode = null) =>
        new() { Succeeded = false, IsDuplicateSubmission = true, ProductId = productId, ProductCode = productCode, Message = message };
}

public sealed class InventoryTransactionResult : ServiceResult
{
    public long? TransactionId { get; init; }
    public string? TransactionCode { get; init; }
    public int? NewQuantity { get; init; }
    public string? NewStockStatus { get; init; }
    public bool IsDuplicateSubmission { get; init; }

    public static InventoryTransactionResult Success(
        long transactionId,
        string transactionCode,
        int newQuantity,
        string newStockStatus,
        string message) =>
        new()
        {
            Succeeded = true,
            TransactionId = transactionId,
            TransactionCode = transactionCode,
            NewQuantity = newQuantity,
            NewStockStatus = newStockStatus,
            Message = message
        };

    public static new InventoryTransactionResult Fail(string message) =>
        new() { Succeeded = false, Message = message };

    public static InventoryTransactionResult Duplicate(string message, long? transactionId = null, string? transactionCode = null) =>
        new()
        {
            Succeeded = false,
            IsDuplicateSubmission = true,
            TransactionId = transactionId,
            TransactionCode = transactionCode,
            Message = message
        };
}
