using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace BuffetManager.Core.Models;

public class TrainingCycle
{
    public int Id { get; set; }

    [Required, MaxLength(120)]
    public string Name { get; set; } = string.Empty;

    public DateTime StartDate { get; set; } = DateTime.Today;
    public DateTime? EndDate { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal OpeningFloor { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal OpeningGameyaDebt { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal? ActualClosingFloor { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal? InventoryVariance { get; set; }

    public bool IsClosed { get; set; }

    [MaxLength(500)]
    public string? Notes { get; set; }

    public ICollection<Invoice> Invoices { get; set; } = new List<Invoice>();
    public ICollection<DailySettlement> DailySettlements { get; set; } = new List<DailySettlement>();
    public ICollection<GameyaPayment> GameyaPayments { get; set; } = new List<GameyaPayment>();
    public ICollection<ReturnRecord> Returns { get; set; } = new List<ReturnRecord>();
    public ICollection<InventoryAudit> InventoryAudits { get; set; } = new List<InventoryAudit>();
}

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

public class DailySettlement
{
    public int Id { get; set; }

    public int CycleId { get; set; }
    public TrainingCycle? Cycle { get; set; }

    public DateTime Date { get; set; } = DateTime.Today;

    /// <summary>
    /// إجمالي المبيعات المخصومة يدوياً من الأرضية في نهاية اليوم
    /// </summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal FloorSalesDeducted { get; set; }

    /// <summary>
    /// لقطة من تكلفة الفواتير الخارجية الفورية في هذا اليوم
    /// </summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal ExternalImmediateCost { get; set; }

    /// <summary>
    /// لقطة من المصروفات التشغيلية الفورية بدون بضاعة في هذا اليوم
    /// </summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal OperatingExpensesCost { get; set; }

    /// <summary>
    /// صافي الكاش المستلم فعلياً في يد الضابط = المبيعات المخصومة - الفواتير الخارجية - المصروفات
    /// </summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal NetCashCollected { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal FloorAddedToday { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal ReturnsDeductedToday { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal FloorAfter { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal GameyaDebtAfter { get; set; }

    [MaxLength(500)]
    public string? Notes { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

public class GameyaPayment
{
    public int Id { get; set; }

    public int CycleId { get; set; }
    public TrainingCycle? Cycle { get; set; }

    public DateTime PaymentDate { get; set; } = DateTime.Today;

    [Column(TypeName = "decimal(18,2)")]
    public decimal Amount { get; set; }

    [MaxLength(100)]
    public string? ReceiptRef { get; set; }

    public bool PaidFromBuffetCash { get; set; } = true;

    [MaxLength(500)]
    public string? Notes { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.Now;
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

public class InventoryAudit
{
    public int Id { get; set; }

    public int CycleId { get; set; }
    public TrainingCycle? Cycle { get; set; }

    public DateTime AuditDate { get; set; } = DateTime.Today;

    [Column(TypeName = "decimal(18,2)")]
    public decimal ExpectedFloor { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal ActualFloor { get; set; }

    /// <summary>
    /// الفرق = الفعلي - المتوقع (السالب عجز، والموجب زيادة)
    /// </summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal Variance { get; set; }

    public bool IsDraft { get; set; }

    public string? DraftDetailsJson { get; set; }

    [MaxLength(500)]
    public string? Notes { get; set; }
}

public class AppSettings
{
    public int Id { get; set; } = 1;

    [MaxLength(200)]
    public string BuffetTitle { get; set; } = "حِسبة — بوفيه مركز تدريب المجندين";

    [MaxLength(256)]
    public string? PasswordHash { get; set; }

    [MaxLength(128)]
    public string? PasswordSalt { get; set; }

    public bool IsDarkTheme { get; set; } = true;

    public bool AutoBackupEnabled { get; set; } = true;

    [MaxLength(500)]
    public string? BackupFolderPath { get; set; }

    [MaxLength(500)]
    public string? SecondaryBackupFolderPath { get; set; }

    public int BackupRetentionCount { get; set; } = 14;

    public DateTime? LastBackupAt { get; set; }

    [MaxLength(300)]
    public string? GeminiApiKey { get; set; }

    [MaxLength(100)]
    public string GeminiModel { get; set; } = "gemini-2.5-flash";

    public bool IsOnboardingCompleted { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal WasteAlertThresholdPercent { get; set; } = 5m;

    [Column(TypeName = "decimal(18,2)")]
    public decimal GameyaDebtAlertLimit { get; set; } = 100_000m;

    public int CompletedScanImageRetentionDays { get; set; } = 30;

    [Column(TypeName = "decimal(18,2)")]
    public decimal HighWasteItemThresholdPercent { get; set; } = 10m;
}

public class MobileInboxItem
{
    public int Id { get; set; }
    public DateTime ReceivedAt { get; set; } = DateTime.Now;

    [MaxLength(100)]
    public string SenderLabel { get; set; } = "جوال الكاشير";

    public InvoiceSourceType SourceTypeHint { get; set; } = InvoiceSourceType.Gameya;

    [MaxLength(500)]
    public string? Note { get; set; }

    [MaxLength(500)]
    public string? ImagePath { get; set; }

    public bool IsProcessed { get; set; }
}

public class PendingScanJob
{
    public int Id { get; set; }

    [Required, MaxLength(500)]
    public string ImageFilePath { get; set; } = string.Empty;

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public PendingScanStatus Status { get; set; } = PendingScanStatus.Queued;

    public string? RawJsonResult { get; set; }

    [MaxLength(1000)]
    public string? ErrorMessage { get; set; }

    public int RetryCount { get; set; }

    public InvoiceSourceType SourceTypeHint { get; set; } = InvoiceSourceType.Gameya;

    [MaxLength(500)]
    public string? Notes { get; set; }

    public int? MobileInboxItemId { get; set; }

    public DateTime? CompletedAtUtc { get; set; }
}
