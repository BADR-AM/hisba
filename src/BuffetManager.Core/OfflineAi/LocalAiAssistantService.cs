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
    public async Task<string> BuildReadOnlyLedgerContextAsync(CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var ledger = new CoreLedgerService(db);
        var reporting = new FinancialReportingService(db, ledger);
        var cycle = await db.TrainingCycles.AsNoTracking().FirstOrDefaultAsync(c => !c.IsClosed, ct)
            ?? await ledger.GetOrCreateActiveCycleAsync();

        var summary = await reporting.GetDashboardSummaryAsync(cycle.Id, DateTime.Today);
        var intel = await new CycleIntelligenceService(db).AnalyzeActiveCycleAsync(DateTime.Today, ct);

        var ctx = new
        {
            CycleName = cycle.Name,
            ElapsedDays = intel.Projection.ElapsedDays,
            EstimatedTotalDays = intel.Projection.EstimatedTotalDays,
            Phase = intel.Projection.Phase.ToString(),
            CurrentFloor = summary.CurrentFloor,
            CurrentGameyaDebt = summary.CurrentGameyaDebt,
            TodaySalesDeducted = summary.TodaySalesDeducted,
            TodayExternalImmediateCost = summary.TodayExternalImmediateCost,
            TodayOperatingExpenses = summary.TodayOperatingExpenses,
            TodayNetCashCollected = summary.TodayNetCashCollected,
            MonthNetRealProfit = summary.MonthNetRealProfit,
            CycleNetRealProfit = summary.TotalCycleNetRealProfit,
            ProjectedRealisticProfit = intel.Projection.ProjectedRealisticProfit,
            SuggestedSafeGameyaPayment = intel.GameyaCash.SuggestedSafePayment,
            CashAnomalies = intel.CashAnomalies.Select(a => a.Explanation).Take(3),
            PriceCreeps = intel.PriceCreeps.Select(p => $"{p.ItemName}: +{p.CostClimbPercent:N1}% (هامش {p.CurrentMarginPercent:N1}%)").Take(3),
            TopWastage = intel.WastagePatterns.Select(w => $"{w.ItemName}: {w.TotalWasteCost:N2} ج.م").Take(3)
        };

        return JsonSerializer.Serialize(ctx, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
    }

    public async Task<AssistantAnswerResult> AskAsync(string question, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(question))
            throw new ArgumentException("اكتب سؤالك أولاً.", nameof(question));

        var readOnlyContext = await BuildReadOnlyLedgerContextAsync(ct);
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
                    return new AssistantAnswerResult(response, UsedLocalLlm: true, avail.InstalledModels[0], stamp);
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.LogWarning("LocalAiAssistant.AskFallback", ex.Message);
        }

        var deterministic = await AnswerDeterministicallyAsync(question, ct);
        return new AssistantAnswerResult(deterministic, UsedLocalLlm: false, "المحرك المحلي (قراءة فقط)", stamp);
    }

    private async Task<string> AnswerDeterministicallyAsync(string question, CancellationToken ct)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var ledger = new CoreLedgerService(db);
        var reporting = new FinancialReportingService(db, ledger);
        var cycle = await db.TrainingCycles.AsNoTracking().FirstOrDefaultAsync(c => !c.IsClosed, ct)
            ?? await ledger.GetOrCreateActiveCycleAsync();
        var s = await reporting.GetDashboardSummaryAsync(cycle.Id, DateTime.Today);
        var intel = await new CycleIntelligenceService(db).AnalyzeActiveCycleAsync(DateTime.Today, ct);

        var q = GeminiInvoiceScannerService.NormalizeArabic(question);
        if (q.Contains("كاش") || q.Contains("نقد") || q.Contains("قل"))
        {
            var sb = new StringBuilder();
            sb.AppendLine($"صافي كاش اليوم: {s.TodayNetCashCollected:N2} ج.م (مبيعات {s.TodaySalesDeducted:N2} - فوري/مصروف {s.TodayExternalImmediateCost + s.TodayOperatingExpenses:N2} ج.م).");
            if (intel.CashAnomalies.Count > 0)
                sb.AppendLine("ملاحظة المحرك الذكي: " + intel.CashAnomalies[0].Explanation);
            return sb.ToString().Trim();
        }

        if (q.Contains("جمعية") || q.Contains("سداد") || q.Contains("دين"))
        {
            return $"دين الجمعية المتبقي: {s.CurrentGameyaDebt:N2} ج.م.\n{intel.GameyaCash.Explanation}";
        }

        if (q.Contains("ربح") || q.Contains("توقع") || q.Contains("دورة"))
        {
            return $"صافي الربح المحاسبي المسجل بالدورة حتى الآن: {s.TotalCycleNetRealProfit:N2} ج.م، والتوقع الواقعي لإغلاق «{cycle.Name}»: {intel.Projection.ProjectedRealisticProfit:N2} ج.م.";
        }

        return $"ملخص الدورة «{cycle.Name}»:\n• الأرضية الحالية: {s.CurrentFloor:N2} ج.م\n• دين الجمعية: {s.CurrentGameyaDebt:N2} ج.م\n• صافي الربح للدورة: {s.TotalCycleNetRealProfit:N2} ج.م\n• توصية السداد الآمن اليوم: {intel.GameyaCash.SuggestedSafePayment:N0} ج.م.\n(لتفعيل المحادثة الحرة بالأدوات المحلية شغّل Ollama محلياً).";
    }
}
