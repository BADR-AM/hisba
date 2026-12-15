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

    public ICollection<InventoryAuditLine> Lines { get; set; } = new List<InventoryAuditLine>();
}

/// <summary>
/// تفاصيل الجرد الفعلي على مستوى الصنف للربط مع الكتالوج وحساب المخزون الدفتري الدقيق
/// </summary>
public class InventoryAuditLine
{
    public int Id { get; set; }

    public int InventoryAuditId { get; set; }
    public InventoryAudit? InventoryAudit { get; set; }

    public int? CatalogItemId { get; set; }
    public CatalogItem? CatalogItem { get; set; }

    [Required, MaxLength(200)]
    public string ItemName { get; set; } = string.Empty;

    [Column(TypeName = "decimal(18,2)")]
    public decimal ExpectedQty { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal ActualQty { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal UnitCostValue { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal UnitSellValue { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal VarianceAmount { get; set; }
}
