namespace SecureGate1.Models;

public class InventoryTransaction
{
    public long TransactionId { get; set; }
    public string TransactionCode { get; set; } = "";
    public long ProductId { get; set; }
    public string ProductCodeSnapshot { get; set; } = "";
    public string ProductNameSnapshot { get; set; } = "";
    public string CategoryNameSnapshot { get; set; } = "";
    public string UnitSnapshot { get; set; } = InventoryUnits.Unit;
    public string TransactionType { get; set; } = "";
    public int Quantity { get; set; }
    public int QuantityBefore { get; set; }
    public int QuantityAfter { get; set; }
    public DateOnly TransactionDate { get; set; }
    public string? ReferenceNumber { get; set; }
    public string? RecipientOrDepartment { get; set; }
    public string? Reason { get; set; }
    public string? Remarks { get; set; }
    public string ProcessedByUserId { get; set; } = "";
    public string ProcessedByNameSnapshot { get; set; } = "";
    public string IdempotencyKey { get; set; } = "";
    public long? ReversedTransactionId { get; set; }
    public bool IsReversal { get; set; }
    public DateTime RecordedAtUtc { get; set; }

    public InventoryProduct Product { get; set; } = null!;
    public ApplicationUser ProcessedByUser { get; set; } = null!;
    public InventoryTransaction? ReversedTransaction { get; set; }
    public InventoryTransaction? ReversalTransaction { get; set; }
}

public static class InventoryTransactionTypes
{
    public const string StockIn = "StockIn";
    public const string StockOut = "StockOut";

    public static readonly IReadOnlyList<string> All =
    [
        StockIn,
        StockOut
    ];

    public static readonly IReadOnlySet<string> ValidSet = new HashSet<string>(All, StringComparer.Ordinal);

    public static string Label(string type) => type switch
    {
        StockIn => "Stock In",
        StockOut => "Stock Out",
        _ => type
    };

    public static string BadgeClass(string type) => type switch
    {
        StockIn => "sg-badge-good",
        StockOut => "sg-badge-warn",
        _ => "sg-badge-neutral"
    };
}

public static class StockOutReasons
{
    public const string EmployeeIssuance = "Employee Issuance";
    public const string DepartmentIssuance = "Department Issuance";
    public const string CompanyUse = "Company Use";
    public const string ApprovedTransfer = "Approved Transfer";
    public const string DamagedOrDefective = "Damaged / Defective Removal";
    public const string MaintenanceOrRepair = "Maintenance / Repair";
    public const string WarrantyReturn = "Warranty Return";
    public const string Other = "Other";
    public const string Reversal = "Transaction Reversal";

    public static readonly IReadOnlyList<string> SelectableOptions =
    [
        EmployeeIssuance,
        DepartmentIssuance,
        CompanyUse,
        ApprovedTransfer,
        DamagedOrDefective,
        MaintenanceOrRepair,
        WarrantyReturn,
        Other
    ];

    public static readonly IReadOnlySet<string> ValidSelectableSet =
        new HashSet<string>(SelectableOptions, StringComparer.Ordinal);
}
