namespace SecureGate1.Models;

public class InventoryProduct
{
    public long ProductId { get; set; }
    public string ProductCode { get; set; } = "";
    public string ProductName { get; set; } = "";
    public int CategoryId { get; set; }
    public string Brand { get; set; } = "";
    public string Model { get; set; } = "";
    public string? Description { get; set; }
    public string? SerialNumber { get; set; }
    public string? NormalizedSerialNumber { get; set; }
    public int Quantity { get; set; }
    public string Unit { get; set; } = InventoryUnits.Unit;
    public int MinimumStockLevel { get; set; } = 5;
    public string? Location { get; set; }
    public bool IsArchived { get; set; }
    public DateTime? ArchivedAtUtc { get; set; }
    public string? ArchivedByUserId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public string CreatedByUserId { get; set; } = "";
    public DateTime UpdatedAtUtc { get; set; }
    public string LastUpdatedByUserId { get; set; } = "";
    public byte[] RowVersion { get; set; } = [];

    public InventoryCategory Category { get; set; } = null!;
    public ApplicationUser CreatedByUser { get; set; } = null!;
    public ApplicationUser LastUpdatedByUser { get; set; } = null!;
    public ApplicationUser? ArchivedByUser { get; set; }
    public ICollection<InventoryTransaction> Transactions { get; set; } = new List<InventoryTransaction>();

    public string StockStatus => InventoryStockStatuses.Compute(Quantity, MinimumStockLevel);
}

public static class InventoryStockStatuses
{
    public const string InStock = "InStock";
    public const string LowStock = "LowStock";
    public const string OutOfStock = "OutOfStock";

    public static readonly IReadOnlyList<string> All =
    [
        InStock,
        LowStock,
        OutOfStock
    ];

    public static readonly IReadOnlySet<string> ValidSet = new HashSet<string>(All, StringComparer.Ordinal);

    public static string Compute(int quantity, int minimumStockLevel)
    {
        if (quantity <= 0)
            return OutOfStock;
        if (quantity <= minimumStockLevel)
            return LowStock;
        return InStock;
    }

    public static string Label(string status) => status switch
    {
        InStock => "In Stock",
        LowStock => "Low Stock",
        OutOfStock => "Out of Stock",
        _ => status
    };

    public static string BadgeClass(string status) => status switch
    {
        InStock => "sg-badge-good",
        LowStock => "sg-badge-warn",
        OutOfStock => "sg-badge-bad",
        _ => "sg-badge-neutral"
    };
}

public static class InventoryUnits
{
    public const string Unit = "Unit";
    public const string Set = "Set";
    public const string Piece = "Piece";
    public const string Box = "Box";
    public const string Pair = "Pair";

    public static readonly IReadOnlyList<string> DefaultOptions =
    [
        Unit,
        Set,
        Piece,
        Box,
        Pair
    ];
}
