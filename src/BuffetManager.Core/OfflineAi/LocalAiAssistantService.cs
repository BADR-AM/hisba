using System.Text;
using System.Text.Json;
using BuffetManager.Core.Data;
using BuffetManager.Core.Intelligence;
using BuffetManager.Core.Models;
using BuffetManager.Core.Services;
using Microsoft.EntityFrameworkCore;
using OllamaSharp;
using OllamaSharp.Models;
using OllamaSharp.Models.Chat;

namespace BuffetManager.Core.OfflineAi;

public sealed record LocalAiAvailability(
    bool IsOllamaReachable,
    string Endpoint,
    IReadOnlyList<string> InstalledModels,
    string? ErrorMessage = null);

public sealed record AssistantAnswerResult(
    string AnswerText,
    bool UsedLocalLlm,
    string ModelUsed,
    string ReadOnlyDataTimestamp);

public interface ILocalAiProvider
{
    Task<LocalAiAvailability> CheckAvailabilityAsync(CancellationToken ct = default);

    Task<string> CompleteChatAsync(
        string systemPrompt,
        string userPrompt,
        string? modelOverride = null,
        IReadOnlyList<string>? base64Images = null,
        CancellationToken ct = default);
}

public sealed class OllamaLocalAiProvider : ILocalAiProvider
{
    private readonly ModelManagerService _models;

    public OllamaLocalAiProvider(ModelManagerService models)
    {
        _models = models;
    }

    public async Task<LocalAiAvailability> CheckAvailabilityAsync(CancellationToken ct = default)
    {
        var cfg = _models.LoadConfig();
        try
        {
            using var client = new OllamaApiClient(new Uri(cfg.OllamaEndpoint));
            bool up = await client.IsRunningAsync(ct);
            if (!up)
                return new LocalAiAvailability(false, cfg.OllamaEndpoint, Array.Empty<string>(), "خدمة Ollama غير قيد التشغيل حالياً.");

            var list = await client.ListLocalModelsAsync(ct);
            var names = list.Select(m => m.Name).Where(n => !string.IsNullOrWhiteSpace(n)).OrderBy(n => n).ToList();
            return new LocalAiAvailability(true, cfg.OllamaEndpoint, names);
        }
        catch (Exception ex)
        {
            return new LocalAiAvailability(false, cfg.OllamaEndpoint, Array.Empty<string>(), ex.Message);
        }
    }

    public async Task<string> CompleteChatAsync(
        string systemPrompt,
        string userPrompt,
        string? modelOverride = null,
        IReadOnlyList<string>? base64Images = null,
        CancellationToken ct = default)
    {
        var cfg = _models.LoadConfig();
        var model = string.IsNullOrWhiteSpace(modelOverride) ? cfg.OllamaChatModel : modelOverride.Trim();

        using var client = new OllamaApiClient(new Uri(cfg.OllamaEndpoint), model);
        var messages = new List<Message>
        {
            new() { Role = ChatRole.System, Content = systemPrompt },
            new()
            {
                Role = ChatRole.User,
                Content = userPrompt,
                Images = base64Images != null && base64Images.Count > 0 ? base64Images.ToArray() : null
            }
        };

        var sb = new StringBuilder();
        await foreach (var chunk in client.ChatAsync(new ChatRequest
        {
            Model = model,
            Messages = messages,
            Stream = false
        }, ct))
        {
            if (!string.IsNullOrEmpty(chunk?.Message?.Content))
                sb.Append(chunk.Message.Content);
        }

        return sb.ToString().Trim();
    }
}

/// <summary>
/// #29 المساعد المالي المحلي «اسأل حِسبة»: يعمل بأدوات قراءة فقط (Read-Only Tools) على بيانات SQLite الحية مع التراجع للتحليل المحلي المباشر عند عدم توفر Ollama.
/// </summary>
public sealed class LocalAiAssistantService
{
    private readonly IDbContextFactory<BuffetDbContext> _dbFactory;
    private readonly ILocalAiProvider _provider;

    public LocalAiAssistantService(IDbContextFactory<BuffetDbContext> dbFactory, ILocalAiProvider provider)
    {
        _dbFactory = dbFactory;
        _provider = provider;
    }

    /// <summary>
    /// استخراج ملخص مالي للقراءة فقط (Read-Only Snapshot) يمنع أي تعديل على قاعدة البيانات.
    /// </summary>
    public async Task<(string ContextJson, CycleIntelligenceSnapshot? Intel, TrainingCycle? Cycle, CycleDashboardSummary? Summary)> BuildReadOnlySnapshotAsync(CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var cycle = await db.TrainingCycles.AsNoTracking().FirstOrDefaultAsync(c => !c.IsClosed, ct)
            ?? await db.TrainingCycles.AsNoTracking().OrderByDescending(c => c.Id).FirstOrDefaultAsync(ct);

        if (cycle == null)
        {
            var emptyJson = JsonSerializer.Serialize(new { ActiveCycle = false, Message = "لا توجد دورة تدريبية مسجلة بعد." },
                new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            return (emptyJson, null, null, null);
        }

        var ledger = new CoreLedgerService(db);
        var reporting = new FinancialReportingService(db, ledger);
        var summary = await reporting.GetDashboardSummaryAsync(cycle.Id, DateTime.Today);
        var intel = cycle.IsClosed ? null : await new CycleIntelligenceService(db).AnalyzeActiveCycleAsync(DateTime.Today, ct);

        var catalogStats = await db.CatalogItems
            .AsNoTracking()
            .GroupBy(c => c.IsActive)
            .Select(g => new { IsActive = g.Key, Count = g.Count() })
            .ToListAsync(ct);
        int activeCatalogCount = catalogStats.FirstOrDefault(x => x.IsActive)?.Count ?? 0;
        int inactiveCatalogCount = catalogStats.FirstOrDefault(x => !x.IsActive)?.Count ?? 0;
        var categoryBreakdown = await db.CatalogItems
            .AsNoTracking()
            .Where(c => c.IsActive)
            .Select(c => c.Category != null ? c.Category.Name : "عام")
            .GroupBy(n => n)
            .Select(g => new { Category = g.Key, Count = g.Count() })
            .OrderByDescending(g => g.Count)
            .Take(6)
            .ToListAsync(ct);
        int cycleInvoicesCount = await db.Invoices.AsNoTracking().CountAsync(i => i.CycleId == cycle.Id, ct);

        var ctx = new
        {
            CycleName = ArabicTimeFormatter.EnforceEuropeanDigits(cycle.Name),
            IsClosed = cycle.IsClosed,
            ElapsedDays = intel?.Projection.ElapsedDays ?? 0,
            EstimatedTotalDays = intel?.Projection.EstimatedTotalDays ?? 30,
            Phase = intel?.Projection.Phase.ToString() ?? "Closed",
            ActiveCatalogItemsCount = activeCatalogCount,
            InactiveCatalogItemsCount = inactiveCatalogCount,
            CategoryItemCounts = categoryBreakdown.Select(c => $"{c.Category}: {c.Count}"),
            CycleInvoicesCount = cycleInvoicesCount,
            CurrentFloor = summary.CurrentFloor,
            CurrentGameyaDebt = summary.CurrentGameyaDebt,
            TodaySalesDeducted = summary.TodaySalesDeducted,
            TodayExternalImmediateCost = summary.TodayExternalImmediateCost,
            TodayOperatingExpenses = summary.TodayOperatingExpenses,
            TodayNetCashCollected = summary.TodayNetCashCollected,
            MonthNetRealProfit = summary.MonthNetRealProfit,
            CycleNetRealProfit = summary.TotalCycleNetRealProfit,
            ProjectedRealisticProfit = intel?.Projection.ProjectedRealisticProfit ?? summary.TotalCycleNetRealProfit,
            SuggestedSafeGameyaPayment = intel?.GameyaCash.SuggestedSafePayment ?? 0m,
            CashAnomalies = intel?.CashAnomalies.Select(a => a.Explanation).Take(3) ?? [],
            PriceCreeps = intel?.PriceCreeps.Select(p => $"{p.ItemName}: +{p.CostClimbPercent:N1}% (هامش {p.CurrentMarginPercent:N1}%)").Take(3) ?? [],
            TopWastage = intel?.WastagePatterns.Select(w => $"{w.ItemName}: {w.TotalWasteCost:N2} ج.م").Take(3) ?? []
        };

        var json = JsonSerializer.Serialize(ctx, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
        return (json, intel, cycle, summary);
    }

    public async Task<string> BuildReadOnlyLedgerContextAsync(CancellationToken ct = default)
    {
        var (json, _, _, _) = await BuildReadOnlySnapshotAsync(ct);
        return json;
    }

    public async Task<AssistantAnswerResult> AskAsync(string question, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(question))
            throw new ArgumentException("اكتب سؤالك أولاً.", nameof(question));

        var (readOnlyContext, precomputedIntel, precomputedCycle, precomputedSummary) = await BuildReadOnlySnapshotAsync(ct);
        var stamp = ArabicTimeFormatter.ToRelativeWithTimestamp(DateTime.Now, "HH:mm");

        try
        {
            var avail = await _provider.CheckAvailabilityAsync(ct);
            if (avail.IsOllamaReachable && avail.InstalledModels.Count > 0)
            {
                const string systemPrompt =
                    "أنت «حِسبة»، مساعد مالي عربي محلي ودقيق. أجب فقط من بيانات القراءة-فقط (JSON) المرفقة، وباستخدام أرقام إنجليزية (0-9) وج.م، وباختصار عملي واضح دون أي اختراع لأرقام غير موجودة.";
                var userPrompt = $"سؤال المستخدم:\n{question.Trim()}\n\nبيانات البوفيه الحية (للقراءة فقط):\n{readOnlyContext}";
                var response = await _provider.CompleteChatAsync(systemPrompt, userPrompt, ct: ct);
                if (!string.IsNullOrWhiteSpace(response))
                {
                    return new AssistantAnswerResult(
                        ArabicTimeFormatter.EnforceEuropeanDigits(response),
                        UsedLocalLlm: true,
                        avail.InstalledModels[0],
                        stamp);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.LogWarning("LocalAiAssistant.AskFallback", ex.Message);
        }

        var deterministic = await AnswerDeterministicallyAsync(question, precomputedCycle, precomputedSummary, precomputedIntel, ct);
        return new AssistantAnswerResult(
            ArabicTimeFormatter.EnforceEuropeanDigits(deterministic),
            UsedLocalLlm: false,
            "المحرك المحلي (قراءة فقط)",
            stamp);
    }

    private async Task<string> AnswerDeterministicallyAsync(
        string question,
        TrainingCycle? cycle,
        CycleDashboardSummary? s,
        CycleIntelligenceSnapshot? intel,
        CancellationToken ct)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        if (cycle == null || s == null)
        {
            int activeOnly = await db.CatalogItems.AsNoTracking().CountAsync(c => c.IsActive, ct);
            return $"لا توجد دورة تدريبية مفتوحة حالياً. إجمالي الأصناف النشطة في الكتالوج: {activeOnly} صنف.";
        }

        var q = GeminiInvoiceScannerService.NormalizeArabic(question);
        if (q.Contains("صنف") || q.Contains("اصناف") || q.Contains("كتالوج") || q.Contains("بضاع"))
        {
            int activeCount = await db.CatalogItems.AsNoTracking().CountAsync(c => c.IsActive, ct);
            int inactiveCount = await db.CatalogItems.AsNoTracking().CountAsync(c => !c.IsActive, ct);
            var byCat = await db.CatalogItems
                .AsNoTracking()
                .Where(c => c.IsActive)
                .Select(c => c.Category != null ? c.Category.Name : "عام")
                .GroupBy(n => n)
                .Select(g => new { Name = g.Key, Count = g.Count() })
                .OrderByDescending(g => g.Count)
                .Take(5)
                .ToListAsync(ct);
            var sb = new StringBuilder();
            sb.AppendLine($"إجمالي الأصناف النشطة في الكتالوج: {activeCount} صنف" + (inactiveCount > 0 ? $" (مع {inactiveCount} صنف غير نشط)." : "."));
            if (byCat.Count > 0)
                sb.AppendLine("التوزيع حسب التصنيف: " + string.Join(" • ", byCat.Select(c => $"{c.Name}: {c.Count}")));
            sb.AppendLine($"قيمة الأرضية الحالية (البضاعة المتاحة): {s.CurrentFloor:N2} ج.م.");
            return sb.ToString().Trim();
        }

        if (q.Contains("هالك") || q.Contains("تالف") || q.Contains("توالف") || q.Contains("مرتجع"))
        {
            if (intel == null || intel.WastagePatterns.Count == 0)
                return $"لا توجد أنماط هالك مقلقة مسجلة في دورة «{cycle.Name}» حتى الآن.";
            var lines = intel.WastagePatterns.Take(4)
                .Select(w => $"• {w.ItemName}: {w.TotalWasteCost:N2} ج.م ({w.ShareOfTotalWastePercent:N1}% من الهالك)");
            return $"أعلى أصناف الهالك في دورة «{cycle.Name}»:\n{string.Join("\n", lines)}";
        }

        if (q.Contains("سعر") || q.Contains("اسعار") || q.Contains("غلي") || q.Contains("تسلل") || q.Contains("هامش"))
        {
            if (intel == null || intel.PriceCreeps.Count == 0)
                return $"لم يرصد المحرك الذكي ارتفاعات حادة في أسعار الشراء داخل دورة «{cycle.Name}» حتى الآن.";
            var lines = intel.PriceCreeps.Take(4)
                .Select(p => $"• {p.ItemName}: ارتفعت التكلفة +{p.CostClimbPercent:N1}% (الهامش الحالي {p.CurrentMarginPercent:N1}%)");
            return $"أصناف تأثرت بزيادة تكلفة الشراء:\n{string.Join("\n", lines)}";
        }

        if (q.Contains("كاش") || q.Contains("نقد") || q.Contains("قل"))
        {
            var sb = new StringBuilder();
            sb.AppendLine($"صافي كاش اليوم: {s.TodayNetCashCollected:N2} ج.م (مبيعات {s.TodaySalesDeducted:N2} - فوري/مصروف {s.TodayExternalImmediateCost + s.TodayOperatingExpenses:N2} ج.م).");
            if (intel != null && intel.CashAnomalies.Count > 0)
                sb.AppendLine("ملاحظة المحرك الذكي: " + intel.CashAnomalies[0].Explanation);
            return sb.ToString().Trim();
        }

        if (q.Contains("جمعية") || q.Contains("سداد") || q.Contains("دين"))
        {
            return $"دين الجمعية المتبقي: {s.CurrentGameyaDebt:N2} ج.م.\n{intel?.GameyaCash.Explanation ?? string.Empty}".Trim();
        }

        if (q.Contains("فاتور") || q.Contains("مشتري"))
        {
            int invCount = await db.Invoices.AsNoTracking().CountAsync(i => i.CycleId == cycle.Id, ct);
            return $"عدد فواتير الدورة «{cycle.Name}»: {invCount} فاتورة.\nالأرضية الحالية: {s.CurrentFloor:N2} ج.م، ودين الجمعية المتبقي: {s.CurrentGameyaDebt:N2} ج.م.";
        }

        if (q.Contains("ربح") || q.Contains("توقع") || q.Contains("دورة"))
        {
            var proj = intel?.Projection.ProjectedRealisticProfit ?? s.TotalCycleNetRealProfit;
            return $"صافي الربح المحاسبي المسجل بالدورة حتى الآن: {s.TotalCycleNetRealProfit:N2} ج.م، والتوقع الواقعي لإغلاق «{cycle.Name}»: {proj:N2} ج.م.";
        }

        int totalItems = await db.CatalogItems.AsNoTracking().CountAsync(c => c.IsActive, ct);
        return $"ملخص الدورة «{cycle.Name}»:\n• الأصناف النشطة: {totalItems} صنف\n• الأرضية الحالية: {s.CurrentFloor:N2} ج.م\n• دين الجمعية: {s.CurrentGameyaDebt:N2} ج.م\n• صافي الربح للدورة: {s.TotalCycleNetRealProfit:N2} ج.م\n• توصية السداد الآمن اليوم: {intel?.GameyaCash.SuggestedSafePayment ?? 0m:N0} ج.م.\n(لتفعيل المحادثة الحرة بالأدوات المحلية شغّل Ollama محلياً).";
    }
}
