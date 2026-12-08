namespace BuffetManager.Core.Models;

public enum InvoiceSourceType
{
    Gameya = 1,          // فاتورة جمعية (تضاف لدين الجمعية الآجل + تضاف متربحة للأرضية)
    ExternalGoods = 2,   // فاتورة خارجية بضاعة (تخصم فوري من كاش اليوم + تضاف متربحة للأرضية)
    ExternalExpense = 3  // مصروف تشغيلي خارجي بدون بضاعة (يخصم فوري من الكاش والربح، لا يزيد الأرضية)
}

public enum PricingMode
{
    UnitBased = 1,       // تسعير بالوحدة الفرعية: (عدد الوحدات × سعر الوحدة) × الكمية
    DirectPrice = 2,     // سعر بيع مباشر للكرتونة/العبوة
    ConsumableZero = 3   // خامة تشغيل بدون تربيح مستقل (سعر البيع = 0)
}

public enum ReturnSourceType
{
    Gameya = 1,          // مرتجع للجمعية: ينقص الأرضية بالمتربح وينقص دين الجمعية بالتكلفة
    External = 2,        // مرتجع لمورد خارجي: ينقص الأرضية بالمتربح ويُسترد كاش (أو يقلل المصروف)
    WasteOrDamage = 3    // تالف / هالك: ينقص الأرضية بالمتربح كخسارة
}

public enum PendingScanStatus
{
    Queued = 1,
    Processing = 2,
    NeedsReview = 3,
    Completed = 4,
    Failed = 5
}

public enum MatchConfidence
{
    High = 1,
    Low = 2,
    Unmatched = 3
}

public enum AlertSeverity
{
    Info = 1,
    Warning = 2,
    Critical = 3
}

public enum AuditActionType
{
    Create = 1,
    Update = 2,
    Delete = 3,
    CloseCycle = 4,
    ApplyAuditDraft = 5,
    DismissAuditDraft = 6,
    BackupAction = 7,
    SecurityAction = 8
}
