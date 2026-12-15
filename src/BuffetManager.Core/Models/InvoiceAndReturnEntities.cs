using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace BuffetManager.Core.Models;

public class Invoice
{
    public int Id { get; set; }

    public int CycleId { get; set; }
    public TrainingCycle? Cycle { get; set; }

    public int SupplierId { get; set; }
    public Supplier? Supplier { get; set; }

    public InvoiceSourceType SourceType { get; set; }

    [MaxLength(60)]
    public string? ReceiptNumber { get; set; }

    [MaxLength(60)]
    public string? StatementNumber { get; set; }

    public DateTime InvoiceDate { get; set; } = DateTime.Today;

    [Column(TypeName = "decimal(18,2)")]
    public decimal TotalCost { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal TotalSellValue { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal ProfitMargin { get; set; }

    [MaxLength(500)]
    public string? ImagePath { get; set; }

    [MaxLength(500)]
    public string? Notes { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public ICollection<InvoiceLine> Lines { get; set; } = new List<InvoiceLine>();
}

public class InvoiceLine
{
    public int Id { get; set; }

    public int InvoiceId { get; set; }
    public Invoice? Invoice { get; set; }

    public int? CatalogItemId { get; set; }
    public CatalogItem? CatalogItem { get; set; }

    [Required, MaxLength(200)]
    public string ItemName { get; set; } = string.Empty;

    public int? CategoryId { get; set; }
    public ItemCategory? Category { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal Quantity { get; set; } = 1;

    [Column(TypeName = "decimal(18,2)")]
    public decimal UnitCostPrice { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal TotalCost { get; set; }

    public PricingMode PricingMode { get; set; } = PricingMode.DirectPrice;

    public int UnitsPerPack { get; set; } = 1;

    [Column(TypeName = "decimal(18,2)")]
    public decimal UnitSellPrice { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal SellPricePerPack { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal TotalSellValue { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal LineProfit { get; set; }
}

public class ReturnRecord
{
    public int Id { get; set; }

    public int CycleId { get; set; }
    public TrainingCycle? Cycle { get; set; }

    public DateTime ReturnDate { get; set; } = DateTime.Today;

    public ReturnSourceType SourceType { get; set; }

    public int? SupplierId { get; set; }
    public Supplier? Supplier { get; set; }

    public int? OriginalInvoiceId { get; set; }
    public Invoice? OriginalInvoice { get; set; }

    [Required, MaxLength(300)]
    public string Description { get; set; } = string.Empty;

    [Column(TypeName = "decimal(18,2)")]
    public decimal TotalCostReturned { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal TotalSellReturned { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal CashRefunded { get; set; }

    [MaxLength(500)]
    public string? Notes { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public ICollection<ReturnLine> Lines { get; set; } = new List<ReturnLine>();
}

public class ReturnLine
{
    public int Id { get; set; }

    public int ReturnRecordId { get; set; }
    public ReturnRecord? ReturnRecord { get; set; }

    public int? CatalogItemId { get; set; }
    public CatalogItem? CatalogItem { get; set; }

    [Required, MaxLength(200)]
    public string ItemName { get; set; } = string.Empty;

    [Column(TypeName = "decimal(18,2)")]
    public decimal Quantity { get; set; } = 1;

    [Column(TypeName = "decimal(18,2)")]
    public decimal UnitCostPrice { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal TotalCost { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal UnitSellPrice { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal TotalSellValue { get; set; }
}
