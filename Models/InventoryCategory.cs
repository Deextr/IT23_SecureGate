namespace SecureGate1.Models;

public class InventoryCategory
{
    public int CategoryId { get; set; }
    public string Name { get; set; } = "";
    public string NormalizedName { get; set; } = "";
    public string? Description { get; set; }
    public bool IsActive { get; set; } = true;
    public int SortOrder { get; set; }
    public DateTime CreatedAtUtc { get; set; }

    public ICollection<InventoryProduct> Products { get; set; } = new List<InventoryProduct>();
}
