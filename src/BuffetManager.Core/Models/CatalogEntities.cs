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

    public int? SupplierId { get; set; }
    public Supplier? PreferredSupplier { get; set; }

    [MaxLength(200)]
    public string NormalizedName { get; set; } = string.Empty;

    [MaxLength(64)]
    public string? Barcode { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal MinStockQuantity { get; set; }

    public bool IsActive { get; set; } = true;

    public DateTime UpdatedAt { get; set; } = DateTime.Now;
}

/// <summary>
/// مرادفات أسماء الأصناف المتعلّمة من الفواتير والربط اليدوي لتحسين دقة المطابقة
/// </summary>
public class CatalogItemAlias
{
    public int Id { get; set; }

    public int CatalogItemId { get; set; }
    public CatalogItem? CatalogItem { get; set; }

    [Required, MaxLength(200)]
    public string AliasName { get; set; } = string.Empty;

    [Required, MaxLength(200)]
    public string NormalizedAlias { get; set; } = string.Empty;

    [MaxLength(40)]
    public string Source { get; set; } = "ManualLink";

    public int UsageCount { get; set; } = 1;

    public DateTime LastUsedAtUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// سجل تطور أسعار الشراء والبيع لكل صنف لاكتشاف تضخم التكلفة وتآكل الهامش
/// </summary>
public class CatalogPriceHistory
{
    public int Id { get; set; }

    public int CatalogItemId { get; set; }
    public CatalogItem? CatalogItem { get; set; }

    public int? InvoiceId { get; set; }
    public Invoice? Invoice { get; set; }

    public int? SupplierId { get; set; }
    public Supplier? Supplier { get; set; }

    public DateTime RecordedAt { get; set; } = DateTime.Now;

    [Column(TypeName = "decimal(18,2)")]
    public decimal CostPrice { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal UnitSellPrice { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal PackSellPrice { get; set; }
}
