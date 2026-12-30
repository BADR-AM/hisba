using BuffetManager.Core.Data;
using BuffetManager.Core.Intelligence;
using BuffetManager.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace BuffetManager.Core.Services;

/// <summary>
/// خدمة استخراج التنبيهات التنفيذية الفورية للوحة التحكم.
/// </summary>
public class ExecutiveAlertService
{
    private readonly BuffetDbContext _db;
    private readonly CoreLedgerService _ledger;

    public ExecutiveAlertService(BuffetDbContext db, CoreLedgerService? ledger = null)
    {
        _db = db;
        _ledger = ledger ?? new CoreLedgerService(db);
    }

    public async Task<List<DashboardAlert>> GetActiveAlertsAsync(int activeCycleId)
    {
        var alerts = new List<DashboardAlert>();
        var cycle = await _db.TrainingCycles.FindAsync(activeCycleId);
        var settings = await _db.AppSettings.AsNoTracking().FirstOrDefaultAsync();

        var pendingInboxCount = await _db.MobileInboxItems.CountAsync(m => !m.IsProcessed);
        if (pendingInboxCount > 0)
        {
            alerts.Add(new DashboardAlert
            {
                Severity = pendingInboxCount >= 3 ? AlertSeverity.Warning : AlertSeverity.Info,
                Title = $"صندوق الموبايل: {pendingInboxCount} عنصر بانتظار المراجعة",
                Description = "توجد صور فواتير أو إشعارات مرسلة من جوال الكاشير لم تُعتمد في الحسابات بعد.",
                ActionLabel = "فتح صندوق الوارد",
                TargetViewKey = "Invoices",
                NavigationParameter = "MobileInbox"
            });
        }

        var pendingScanCount = await _db.PendingScanJobs.CountAsync(j =>
            j.Status == PendingScanStatus.Queued ||
            j.Status == PendingScanStatus.Failed ||
            j.Status == PendingScanStatus.NeedsReview);
        if (pendingScanCount > 0)
        {
            alerts.Add(new DashboardAlert
            {
                Severity = AlertSeverity.Info,
                Title = $"طابور الذكاء الاصطناعي: {pendingScanCount} فاتورة قيد الانتظار/المراجعة",
                Description = "توجد فواتير ممسوحة ضوئياً بانتظار المراجعة أو إعادة المعالجة عند توفر الإنترنت.",
                ActionLabel = "مراجعة الطابور",
                TargetViewKey = "Invoices",
                NavigationParameter = "ScanQueue"
            });
        }

        if (settings != null &&
            !string.IsNullOrWhiteSpace(settings.SecondaryBackupFolderPath) &&
            settings.LastSecondaryBackupOk == false)
        {
            alerts.Add(new DashboardAlert
            {
                Severity = AlertSeverity.Warning,
                Title = "تعذّر النسخ الاحتياطي الثانوي (الفلاشة / المجلد السحابي)",
                Description = string.IsNullOrWhiteSpace(settings.LastSecondaryBackupError)
                    ? "لم تكتمل نسخة الأمان على المسار الثانوي. تأكد من توصيل الفلاشة أو توفر المسار."
                    : $"فشل النسخ إلى المسار الثانوي: {settings.LastSecondaryBackupError}",
                ActionLabel = "فتح إعدادات النسخ",
                TargetViewKey = "Settings",
                NavigationParameter = "Backup"
            });
        }

        var backupOverdue = settings is { AutoBackupEnabled: true } &&
            ((settings.LastBackupAt.HasValue && (DateTime.Now - settings.LastBackupAt.Value).TotalDays >= 7) ||
             (!settings.LastBackupAt.HasValue && cycle != null && (DateTime.Today - cycle.StartDate.Date).TotalDays >= 3));
        if (backupOverdue)
        {
            alerts.Add(new DashboardAlert
            {
                Severity = AlertSeverity.Warning,
                Title = settings!.LastBackupAt.HasValue
                    ? "مرّ أكثر من 7 أيام دون نسخة احتياطية"
                    : "لم يتم إنشاء أي نسخة احتياطية منذ أكثر من 3 أيام",
                Description = "يُنصح بأخذ نسخة احتياطية كاملة الآن لحماية قاعدة البيانات وصور الفواتير.",
                ActionLabel = "نسخ احتياطي الآن",
                TargetViewKey = "Settings",
                NavigationParameter = "Backup"
            });
        }

        if (cycle != null)
        {
            var yesterday = DateTime.Today.AddDays(-1);
            var startDate = cycle.StartDate.Date;
            if (startDate <= yesterday)
            {
                var settledDates = (await _db.DailySettlements
                    .Where(s => s.CycleId == activeCycleId && s.Date.Date >= startDate && s.Date.Date <= yesterday)
                    .Select(s => s.Date)
                    .ToListAsync())
                    .Select(d => d.Date)
                    .ToHashSet();

                int missingDays = 0;
                for (var d = startDate; d <= yesterday; d = d.AddDays(1))
                {
                    if (!settledDates.Contains(d))
                        missingDays++;
                }

                if (missingDays > 0)
                {
                    alerts.Add(new DashboardAlert
                    {
                        Severity = missingDays >= 3 ? AlertSeverity.Critical : AlertSeverity.Warning,
                        Title = missingDays == 1
                            ? "تسوية ليلية مفقودة ليوم واحد"
                            : $"توجد {missingDays} أيام تشغيل بدون تسوية ليلية",
                        Description = "لم يتم تسجيل «التقفيل الليلي - التنزيل» للأيام المنقضية من الدورة النشطة.",
                        ActionLabel = "تسجيل التقفيل الليلي",
                        TargetViewKey = "DailySettlement",
                        NavigationParameter = "FocusInput"
                    });
                }
            }

            var wasteThreshold = settings != null ? settings.WasteAlertThresholdPercent : 5m;
            if (wasteThreshold > 0m)
            {
                var purchases = await _db.Invoices
                    .Where(i => i.CycleId == activeCycleId && i.SourceType != InvoiceSourceType.ExternalExpense)
                    .Select(i => new { i.TotalCost, i.TotalSellValue })
                    .ToListAsync();
                var totalPurchasesCost = purchases.Sum(i => i.TotalCost);
                var totalPurchasesSell = purchases.Sum(i => i.TotalSellValue);

                var wasteEntries = await _db.Returns
                    .Where(r => r.CycleId == activeCycleId && r.SourceType == ReturnSourceType.WasteOrDamage)
                    .Select(r => new { r.TotalCostReturned, r.TotalSellReturned })
                    .ToListAsync();

                var totalWasteCost = wasteEntries.Sum(w => w.TotalCostReturned);
                var totalWasteSell = wasteEntries.Sum(w => w.TotalSellReturned);

                if (totalWasteCost > 0m || totalWasteSell > 0m)
                {
                    decimal wasteRatio = totalWasteCost > 0m
                        ? (totalPurchasesCost > 0m ? Math.Round((totalWasteCost / totalPurchasesCost) * 100m, 2) : 100m)
                        : (totalPurchasesSell > 0m ? Math.Round((totalWasteSell / totalPurchasesSell) * 100m, 2) : 100m);
                    decimal displayWasteAmount = totalWasteCost > 0m ? totalWasteCost : totalWasteSell;

                    if (wasteRatio >= wasteThreshold)
                    {
                        alerts.Add(new DashboardAlert
                        {
                            Severity = wasteRatio >= wasteThreshold * 2m ? AlertSeverity.Critical : AlertSeverity.Warning,
                            Title = $"ارتفاع نسبة الهالك والتالف ({wasteRatio:N1}%)",
                            Description = $"تجاوز إجمالي الهالك ({displayWasteAmount:N2} ج.م) الحد التنبيهي المحدد ({wasteThreshold:N1}% من المشتريات).",
                            ActionLabel = "مراجعة المرتجعات والهالك",
                            TargetViewKey = "ReturnsAndPayments",
                            NavigationParameter = "WasteReturns"
                        });
                    }
                }
            }

            var debtLimit = settings != null ? settings.GameyaDebtAlertLimit : 100_000m;
            if (debtLimit > 0m)
            {
                var currentDebt = await _ledger.ComputeGameyaDebtAtCycleEndAsync(activeCycleId);
                if (currentDebt > debtLimit)
                {
                    alerts.Add(new DashboardAlert
                    {
                        Severity = currentDebt >= debtLimit * 1.25m ? AlertSeverity.Critical : AlertSeverity.Warning,
                        Title = $"استحقاق الجمعية تجاوز السقف ({currentDebt:N2} ج.م)",
                        Description = $"تجاوز صافي مديونية الجمعية الآجل الحد التنبيهي ({debtLimit:N2} ج.م). يُنصح بتسجيل دفعة سداد.",
                        ActionLabel = "سداد الجمعية",
                        TargetViewKey = "ReturnsAndPayments",
                        NavigationParameter = "GameyaSettlement"
                    });
                }
            }
        }

        // Price spike / margin erosion alert unified with PatternAndAnomalyDetector (scoped to 120 days or active cycle invoices)
        var recentCutoff = DateTime.Today.AddDays(-120);
        var activeCatalog = await _db.CatalogItems
            .AsNoTracking()
            .Where(c => c.IsActive)
            .ToListAsync();
        var priceHistoryRows = await _db.CatalogPriceHistories
            .AsNoTracking()
            .Include(p => p.Invoice)
            .Where(p => p.RecordedAt >= recentCutoff || (p.Invoice != null && p.Invoice.CycleId == activeCycleId))
            .OrderByDescending(p => p.RecordedAt)
            .ThenByDescending(p => p.Id)
            .Take(2000)
            .ToListAsync();

        var spikedItems = PatternAndAnomalyDetector.DetectPriceCreep(
            activeCatalog,
            priceHistoryRows,
            minClimbPercent: 10m,
            targetMarginFloorPercent: 15m,
            minSamples: 2,
            maxResults: 5);

        if (spikedItems.Count > 0)
        {
            var top = spikedItems[0];
            alerts.Add(new DashboardAlert
            {
                Severity = top.CostClimbPercent >= 20m ? AlertSeverity.Critical : AlertSeverity.Warning,
                Title = spikedItems.Count == 1
                    ? $"ارتفاع تكلفة «{top.ItemName}» (+{top.CostClimbPercent:N1}%)"
                    : $"تآكل هامش الربح لـ {spikedItems.Count} أصناف (أبرزها: {top.ItemName} +{top.CostClimbPercent:N1}%)",
                Description = $"ارتفع سعر شراء «{top.ItemName}» من {top.FirstCostInWindow:N2} إلى {top.LatestCostInWindow:N2} ج.م دون تعديل مكافئ لسعر البيع (السعر المقترح: {top.SuggestedNewSellPrice:N2} ج.م).",
                ActionLabel = "مراجعة الكتالوج",
                TargetViewKey = "Catalog",
                NavigationParameter = "PriceSpike"
            });
        }

        return alerts;
    }
}
