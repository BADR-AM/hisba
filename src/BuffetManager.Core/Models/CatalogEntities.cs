using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace BuffetManager.Core.Models;

public class Supplier
{
    public int Id { get; set; }

    [Required, MaxLength(150)]
    public string Name { get; set; } = string.Empty;

    public bool IsGameya { get; set; }

    [MaxLength(50)]
    public string? Phone { get; set; }

    [MaxLength(300)]
    public string? Notes { get; set; }
}

public class ItemCategory
{
    public int Id { get; set; }

    [Required, MaxLength(100)]
    public string Name { get; set; } = string.Empty;

    public bool IsProfitGroup { get; set; }

    [MaxLength(20)]
    public string ColorHex { get; set; } = "#3B82F6";

    public ICollection<CatalogItem> Items { get; set; } = new List<CatalogItem>();
}

public class CatalogItem
{
    public int Id { get; set; }

    [Required, MaxLength(200)]
    public string Name { get; set; } = string.Empty;

    public PricingMode PricingMode { get; set; } = PricingMode.UnitBased;

    public int UnitsPerPack { get; set; } = 1;

    [Column(TypeName = "decimal(18,2)")]
    public decimal DefaultUnitSellPrice { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal DefaultCostPrice { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal DefaultSellPrice { get; set; }

    public int? CategoryId { get; set; }
    public ItemCategory? Category { get; set; }

    public bool IsActive { get; set; } = true;

    public DateTime UpdatedAt { get; set; } = DateTime.Now;
}
