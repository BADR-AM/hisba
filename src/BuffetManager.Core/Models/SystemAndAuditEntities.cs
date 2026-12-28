using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace BuffetManager.Core.Models;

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
    public string GeminiModel { get; set; } = Services.GeminiInvoiceScannerService.DefaultModel;

    public bool IsOnboardingCompleted { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal WasteAlertThresholdPercent { get; set; } = 5m;

    [Column(TypeName = "decimal(18,2)")]
    public decimal GameyaDebtAlertLimit { get; set; } = 100_000m;

    public int CompletedScanImageRetentionDays { get; set; } = 30;

    [Column(TypeName = "decimal(18,2)")]
    public decimal HighWasteItemThresholdPercent { get; set; } = 10m;

    public bool EnableLocalSyncServer { get; set; } = true;

    public bool? LastSecondaryBackupOk { get; set; }

    [MaxLength(400)]
    public string? LastSecondaryBackupError { get; set; }

    public DateTime? LastSecondaryBackupAt { get; set; }

    public int ArchivedAttachmentsRetentionDays { get; set; } = 180;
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

    public int? CycleId { get; set; }
    public TrainingCycle? Cycle { get; set; }

    public int? ProcessedInvoiceId { get; set; }
    public Invoice? ProcessedInvoice { get; set; }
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
    public MobileInboxItem? MobileInboxItem { get; set; }

    public int? ResultingInvoiceId { get; set; }
    public Invoice? ResultingInvoice { get; set; }

    public DateTime? CompletedAtUtc { get; set; }
}

/// <summary>
/// سجل تدقيق مالي غير قابل للتعديل أو الحذف (Append-Only Audit Log)
/// </summary>
public class AuditLog
{
    public int Id { get; set; }

    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;

    public AuditActionType ActionType { get; set; }

    [Required, MaxLength(80)]
    public string EntityType { get; set; } = string.Empty;

    public int? EntityId { get; set; }

    public int? CycleId { get; set; }

    [Required, MaxLength(100)]
    public string Actor { get; set; } = "النظام";

    [Required, MaxLength(500)]
    public string Summary { get; set; } = string.Empty;

    public string? OldValuesJson { get; set; }

    public string? NewValuesJson { get; set; }
}
