using System.Globalization;
using System.Text;
using BuffetManager.Core.Models;
using BuffetManager.Core.Services;
using Whisper.net;

namespace BuffetManager.Core.OfflineAi;

public enum VoiceDraftIntent
{
    Unknown = 0,
    InvoiceDraft = 1,
    DailySettlementDraft = 2
}

public sealed record VoiceParsedLine(
    string ItemName,
    int? MatchedCatalogItemId,
    decimal Quantity,
    decimal? UnitCostPrice);

public sealed record VoiceCommandDraft(
    string RawTranscript,
    VoiceDraftIntent Intent,
    InvoiceSourceType? SourceTypeHint,
    decimal? SettlementSalesAmount,
    IReadOnlyList<VoiceParsedLine> Lines,
    bool RequiresHumanReview = true,
    string Summary = "");

/// <summary>
/// #30 الإدخال الصوتي العربي الأوفلاين عبر Whisper.net وتحويل الإملاء لمسودة مراجعة بشرية (لا يُعتمد تلقائياً).
/// </summary>
public sealed class VoiceCommandService : IDisposable
{
    private readonly ModelManagerService _models;
    private readonly object _factoryLock = new();
    private WhisperFactory? _cachedFactory;
    private string? _cachedModelPath;

    private static readonly Dictionary<string, decimal> ArabicSpokenNumbers = new(StringComparer.Ordinal)
    {
        ["صفر"] = 0m, ["واحد"] = 1m, ["واحدة"] = 1m, ["اتنين"] = 2m, ["اثنين"] = 2m,
        ["تلاتة"] = 3m, ["ثلاثة"] = 3m, ["اربعة"] = 4m, ["خمسة"] = 5m, ["ستة"] = 6m,
        ["سبعة"] = 7m, ["تمانية"] = 8m, ["ثمانية"] = 8m, ["تسعة"] = 9m, ["عشرة"] = 10m,
        ["حداشر"] = 11m, ["اتناشر"] = 12m, ["خمستاشر"] = 15m, ["عشرين"] = 20m,
        ["تلاتين"] = 30m, ["اربعين"] = 40m, ["خمسين"] = 50m, ["ستين"] = 60m,
        ["سبعين"] = 70m, ["تمانين"] = 80m, ["تسعين"] = 90m,
        ["مية"] = 100m, ["مائة"] = 100m, ["ميتين"] = 200m,
        ["خمسماية"] = 500m, ["خمسمية"] = 500m, ["الف"] = 1000m, ["الفين"] = 2000m
    };

    public VoiceCommandService(ModelManagerService models)
    {
        _models = models;
    }

    public string? GetInstalledWhisperModelPath()
    {
        var cfg = _models.LoadConfig();
        var preferred = _models.GetModelFilePath(cfg.SelectedWhisperModel);
        if (File.Exists(preferred) && new FileInfo(preferred).Length > 4096)
            return preferred;

        foreach (var candidate in _models.ListManagedModels().Where(m => m.Kind != ManagedModelKind.SileroVad && m.IsInstalled))
            return candidate.FullPath;

        return null;
    }

    private WhisperFactory GetOrLoadFactory(string modelPath)
    {
        lock (_factoryLock)
        {
            if (_cachedFactory != null && string.Equals(_cachedModelPath, modelPath, StringComparison.OrdinalIgnoreCase))
                return _cachedFactory;

            _cachedFactory?.Dispose();
            _cachedFactory = WhisperFactory.FromPath(modelPath);
            _cachedModelPath = modelPath;
            return _cachedFactory;
        }
    }

    public async Task<string> TranscribeWaveStreamAsync(Stream wavStream, CancellationToken ct = default)
    {
        var modelPath = GetInstalledWhisperModelPath()
            ?? throw new InvalidOperationException("نموذج Whisper العربي غير مثبت بعد. قم بتنزيله من الإعدادات ← الذكاء المحلي.");

        var factory = GetOrLoadFactory(modelPath);
        await using var processor = factory.CreateBuilder()
            .WithLanguage("ar")
            .Build();

        var sb = new StringBuilder();
        await foreach (var seg in processor.ProcessAsync(wavStream, ct))
        {
            if (!string.IsNullOrWhiteSpace(seg.Text))
                sb.Append(' ').Append(seg.Text.Trim());
        }

        return ArabicTimeFormatter.EnforceEuropeanDigits(sb.ToString().Trim());
    }

    public async Task<string> TranscribePcm16MonoAsync(ReadOnlyMemory<short> pcmSamples, CancellationToken ct = default)
    {
        var modelPath = GetInstalledWhisperModelPath()
            ?? throw new InvalidOperationException("نموذج Whisper العربي غير مثبت بعد. قم بتنزيله من الإعدادات ← الذكاء المحلي.");

        var floats = ConvertPcm16ToFloat(pcmSamples);

        var factory = GetOrLoadFactory(modelPath);
        await using var processor = factory.CreateBuilder()
            .WithLanguage("ar")
            .Build();

        var sb = new StringBuilder();
        await foreach (var seg in processor.ProcessAsync(floats, ct))
        {
            if (!string.IsNullOrWhiteSpace(seg.Text))
                sb.Append(' ').Append(seg.Text.Trim());
        }

        return ArabicTimeFormatter.EnforceEuropeanDigits(sb.ToString().Trim());
    }

    public void Dispose()
    {
        lock (_factoryLock)
        {
            _cachedFactory?.Dispose();
            _cachedFactory = null;
            _cachedModelPath = null;
        }
    }

    private static float[] ConvertPcm16ToFloat(ReadOnlyMemory<short> pcmSamples)
    {
        var samples = pcmSamples.Span;
        var floats = new float[samples.Length];
        for (int i = 0; i < samples.Length; i++)
            floats[i] = samples[i] / 32768f;
        return floats;
    }

    /// <summary>
    /// تحليل النص العربي المنطوق (أو المكتوب) وتحويله إلى مسودة فاتورة أو تقفيل يومي للمراجعة البشرية دائماً.
    /// </summary>
    public static VoiceCommandDraft ParseArabicVoiceCommand(
        string transcript,
        IReadOnlyList<CatalogItem> catalog,
        IReadOnlyList<CatalogItemAlias>? aliases = null)
    {
        if (string.IsNullOrWhiteSpace(transcript))
            return new VoiceCommandDraft(string.Empty, VoiceDraftIntent.Unknown, null, null, Array.Empty<VoiceParsedLine>(), true, "لم يتم التقاط كلام واضح.");

        var normalized = GeminiInvoiceScannerService.NormalizeArabic(ArabicTimeFormatter.EnforceEuropeanDigits(transcript));
        var tokens = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        // 1. هل هو أمر تقفيل يومي؟ ("تقفيل اليوم 3500" / "مبيعات اليوم 4200")
        if (normalized.Contains("تقفيل") || normalized.Contains("درج") || (normalized.Contains("مبيعات") && !normalized.Contains("فاتور")))
        {
            var amount = ExtractNumbersFromTokens(tokens).LastOrDefault();
            return new VoiceCommandDraft(
                RawTranscript: transcript.Trim(),
                Intent: VoiceDraftIntent.DailySettlementDraft,
                SourceTypeHint: null,
                SettlementSalesAmount: amount > 0m ? amount : null,
                Lines: Array.Empty<VoiceParsedLine>(),
                RequiresHumanReview: true,
                Summary: amount > 0m
                    ? $"مسودة تقفيل يومي بمبلغ {amount:N2} ج.م (للمراجعة قبل الحفظ)"
                    : "مسودة تقفيل يومي — أدخل المبلغ يدوياً للمراجعة");
        }

        // 2. مسودة فاتورة مشتريات / مصروف
        InvoiceSourceType srcHint = normalized.Contains("خارج")
            ? (normalized.Contains("مصروف") ? InvoiceSourceType.ExternalExpense : InvoiceSourceType.ExternalGoods)
            : InvoiceSourceType.Gameya;

        var segments = normalized.Split([" و ", " ثم ", ","], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var parsedLines = new List<VoiceParsedLine>();

        foreach (var seg in segments)
        {
            var segTokens = seg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var nums = ExtractNumbersFromTokens(segTokens);
            decimal qty = nums.Count > 0 && nums[0] > 0m ? nums[0] : 1m;
            decimal? unitCost = null;

            // عند ذكر "ب 120" أو وجود رقمين
            int biIdx = Array.FindIndex(segTokens, t => t == "ب" || t == "بسعر");
            if (biIdx >= 0 && biIdx + 1 < segTokens.Length && TryParseArabicOrNumericToken(segTokens[biIdx + 1], out var explicitCost))
            {
                unitCost = explicitCost;
            }
            else if (nums.Count >= 2)
            {
                unitCost = nums[^1];
            }

            // مطابقة أفضل صنف بالكتالوج من الكلمات غير الرقمية
            var phraseWords = segTokens
                .Where(t => !TryParseArabicOrNumericToken(t, out _) &&
                            t is not ("فاتوره" or "فاتورة" or "جمعيه" or "جمعية" or "خارجي" or "خارجيه" or "خارجية" or "كرتونه" or "كرتونة" or "ب" or "بسعر" or "سجل" or "اضف"))
                .ToList();
            var phrase = string.Join(" ", phraseWords);
            if (string.IsNullOrWhiteSpace(phrase)) continue;

            var matched = FindBestCatalogMatch(phrase, catalog, aliases);
            parsedLines.Add(new VoiceParsedLine(
                ItemName: matched?.Name ?? phrase,
                MatchedCatalogItemId: matched?.Id,
                Quantity: qty,
                UnitCostPrice: unitCost ?? matched?.DefaultCostPrice));
        }

        if (parsedLines.Count == 0 && !normalized.Contains("فاتور"))
        {
            return new VoiceCommandDraft(transcript.Trim(), VoiceDraftIntent.Unknown, null, null, Array.Empty<VoiceParsedLine>(), true,
                "لم يتم التعرف على صنف أو أمر تقفيل — عدّل النص أو افتح المعالج.");
        }

        return new VoiceCommandDraft(
            RawTranscript: transcript.Trim(),
            Intent: VoiceDraftIntent.InvoiceDraft,
            SourceTypeHint: srcHint,
            SettlementSalesAmount: null,
            Lines: parsedLines,
            RequiresHumanReview: true,
            Summary: $"مسودة فاتورة ({parsedLines.Count} بند) جاهزة للمراجعة البشرية");
    }

    private static CatalogItem? FindBestCatalogMatch(
        string normalizedPhrase,
        IReadOnlyList<CatalogItem> catalog,
        IReadOnlyList<CatalogItemAlias>? aliases)
    {
        var active = catalog.Where(c => c.IsActive).ToList();
        var phraseTokens = normalizedPhrase.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        var exact = active.FirstOrDefault(c =>
        {
            var cn = string.IsNullOrWhiteSpace(c.NormalizedName) ? GeminiInvoiceScannerService.NormalizeArabic(c.Name) : c.NormalizedName;
            return cn == normalizedPhrase || cn.Contains(normalizedPhrase, StringComparison.Ordinal) || normalizedPhrase.Contains(cn, StringComparison.Ordinal);
        });
        if (exact != null) return exact;

        if (aliases != null)
        {
            var aliasHit = aliases.FirstOrDefault(a =>
                a.NormalizedAlias.Contains(normalizedPhrase, StringComparison.Ordinal) ||
                normalizedPhrase.Contains(a.NormalizedAlias, StringComparison.Ordinal));
            if (aliasHit != null)
                return active.FirstOrDefault(c => c.Id == aliasHit.CatalogItemId);
        }

        return active
            .Select(c =>
            {
                var cn = string.IsNullOrWhiteSpace(c.NormalizedName) ? GeminiInvoiceScannerService.NormalizeArabic(c.Name) : c.NormalizedName;
                int hits = phraseTokens.Count(t => cn.Contains(t, StringComparison.Ordinal));
                return (Item: c, Hits: hits);
            })
            .Where(x => x.Hits > 0)
            .OrderByDescending(x => x.Hits)
            .Select(x => x.Item)
            .FirstOrDefault();
    }

    private static List<decimal> ExtractNumbersFromTokens(string[] tokens)
    {
        var list = new List<decimal>();
        foreach (var tok in tokens)
        {
            if (TryParseArabicOrNumericToken(tok, out var num))
                list.Add(num);
        }
        return list;
    }

    private static bool TryParseArabicOrNumericToken(string rawToken, out decimal number)
    {
        var clean = ArabicTimeFormatter.EnforceEuropeanDigits(rawToken.Trim());
        if (clean.StartsWith('ب') && clean.Length > 1 && char.IsDigit(clean[1]))
            clean = clean[1..];

        if (decimal.TryParse(clean, NumberStyles.Any, CultureInfo.InvariantCulture, out number))
            return true;

        var norm = GeminiInvoiceScannerService.NormalizeArabic(clean);
        return ArabicSpokenNumbers.TryGetValue(norm, out number);
    }
}
