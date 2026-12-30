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
    private WhisperVadFactory? _cachedVadFactory;
    private string? _cachedVadPath;

    private static readonly Dictionary<string, decimal> ArabicSpokenNumbers = new(StringComparer.Ordinal)
    {
        ["صفر"] = 0m, ["ربع"] = 0.25m, ["نص"] = 0.5m, ["نصف"] = 0.5m,
        ["واحد"] = 1m, ["واحدة"] = 1m, ["اتنين"] = 2m, ["اثنين"] = 2m,
        ["تلاتة"] = 3m, ["ثلاثة"] = 3m, ["تلاته"] = 3m, ["ثلاثه"] = 3m,
        ["اربعة"] = 4m, ["اربع"] = 4m, ["اربعه"] = 4m,
        ["خمسة"] = 5m, ["خمس"] = 5m, ["خمسه"] = 5m,
        ["ستة"] = 6m, ["ست"] = 6m, ["سته"] = 6m,
        ["سبعة"] = 7m, ["سبع"] = 7m, ["سبعه"] = 7m,
        ["تمانية"] = 8m, ["ثمانية"] = 8m, ["تمن"] = 8m, ["تمانيه"] = 8m, ["ثمانيه"] = 8m,
        ["تسعة"] = 9m, ["تسع"] = 9m, ["تسعه"] = 9m,
        ["عشرة"] = 10m, ["عشره"] = 10m, ["عشر"] = 10m,
        ["حداشر"] = 11m, ["احداشر"] = 11m, ["اتناشر"] = 12m, ["اثناشر"] = 12m,
        ["تلتاشر"] = 13m, ["اربعتاشر"] = 14m, ["خمستاشر"] = 15m, ["ستاشر"] = 16m,
        ["سبعتاشر"] = 17m, ["تمنتاشر"] = 18m, ["تسعتاشر"] = 19m,
        ["عشرين"] = 20m, ["عشرون"] = 20m, ["تلاتين"] = 30m, ["ثلاثين"] = 30m,
        ["اربعين"] = 40m, ["خمسين"] = 50m, ["ستين"] = 60m,
        ["سبعين"] = 70m, ["تمانين"] = 80m, ["ثمانين"] = 80m, ["تسعين"] = 90m,
        ["مية"] = 100m, ["ميه"] = 100m, ["مائة"] = 100m, ["مائه"] = 100m,
        ["ميتين"] = 200m, ["مئتين"] = 200m,
        ["تلتمية"] = 300m, ["تلتميه"] = 300m, ["تلتماية"] = 300m, ["ثلاثمائة"] = 300m,
        ["ربعمية"] = 400m, ["ربعميه"] = 400m, ["ربعماية"] = 400m, ["اربعمائة"] = 400m,
        ["خمسماية"] = 500m, ["خمسمية"] = 500m, ["خمسميه"] = 500m, ["خمسمائة"] = 500m,
        ["ستمية"] = 600m, ["ستميه"] = 600m, ["ستماية"] = 600m, ["ستمائة"] = 600m,
        ["سبعمية"] = 700m, ["سبعميه"] = 700m, ["سبعماية"] = 700m, ["سبعمائة"] = 700m,
        ["تمنمية"] = 800m, ["تمنميه"] = 800m, ["تمنماية"] = 800m, ["ثمانمائة"] = 800m,
        ["تسعمية"] = 900m, ["تسعميه"] = 900m, ["تسعماية"] = 900m, ["تسعمائة"] = 900m,
        ["الف"] = 1000m, ["الفين"] = 2000m,
        ["تلتلاف"] = 3000m, ["تلاتالاف"] = 3000m,
        ["اربعتلاف"] = 4000m, ["خمستلاف"] = 5000m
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

    public string? GetInstalledVadModelPath()
    {
        var vadPath = _models.GetModelFilePath(ManagedModelKind.SileroVad);
        return File.Exists(vadPath) && new FileInfo(vadPath).Length > 4096 ? vadPath : null;
    }

    private WhisperVadFactory GetOrLoadVadFactory(string vadPath)
    {
        lock (_factoryLock)
        {
            if (_cachedVadFactory != null && string.Equals(_cachedVadPath, vadPath, StringComparison.OrdinalIgnoreCase))
                return _cachedVadFactory;

            _cachedVadFactory?.Dispose();
            _cachedVadFactory = WhisperVadFactory.FromPath(vadPath);
            _cachedVadPath = vadPath;
            return _cachedVadFactory;
        }
    }

    private async Task<float[]> TrimSilenceWithVadOrRmsAsync(float[] samples, CancellationToken ct)
    {
        if (samples.Length < 4800) return samples;

        var vadPath = GetInstalledVadModelPath();
        if (vadPath != null)
        {
            try
            {
                var vadFactory = GetOrLoadVadFactory(vadPath);
                await using var vad = vadFactory.CreateBuilder()
                    .WithThreshold(0.5f)
                    .WithSpeechPadding(TimeSpan.FromMilliseconds(200))
                    .Build();

                var speechRanges = new List<(int Start, int End)>();
                foreach (var seg in await vad.DetectSpeechAsync(samples, ct))
                {
                    int start = Math.Clamp((int)(seg.Start.TotalSeconds * 16000), 0, samples.Length);
                    int end = Math.Clamp((int)(seg.End.TotalSeconds * 16000), start, samples.Length);
                    if (end > start)
                        speechRanges.Add((start, end));
                }

                if (speechRanges.Count > 0)
                {
                    int totalLen = speechRanges.Sum(r => r.End - r.Start);
                    var trimmed = new float[totalLen];
                    int offset = 0;
                    foreach (var (s, e) in speechRanges)
                    {
                        Array.Copy(samples, s, trimmed, offset, e - s);
                        offset += (e - s);
                    }
                    return trimmed;
                }
            }
            catch
            {
                // Fallback safely to original audio if Silero VAD cannot process a short clip
            }
        }

        // Fallback lightweight RMS edge trimming for silence > 0.25s
        const float rmsThreshold = 0.008f;
        const int windowSize = 1600; // 100ms
        int firstSpeech = 0;
        for (int i = 0; i + windowSize <= samples.Length; i += windowSize / 2)
        {
            if (ComputeRms(samples, i, windowSize) >= rmsThreshold)
            {
                firstSpeech = Math.Max(0, i - 1600);
                break;
            }
        }
        int lastSpeech = samples.Length;
        for (int i = samples.Length - windowSize; i >= firstSpeech; i -= windowSize / 2)
        {
            if (ComputeRms(samples, i, windowSize) >= rmsThreshold)
            {
                lastSpeech = Math.Min(samples.Length, i + windowSize + 1600);
                break;
            }
        }
        int trimmedLen = lastSpeech - firstSpeech;
        if (trimmedLen >= 3200 && trimmedLen < samples.Length)
        {
            var outArr = new float[trimmedLen];
            Array.Copy(samples, firstSpeech, outArr, 0, trimmedLen);
            return outArr;
        }
        return samples;
    }

    private static float ComputeRms(float[] samples, int start, int length)
    {
        double sumSq = 0;
        int end = Math.Min(samples.Length, start + length);
        int count = Math.Max(1, end - start);
        for (int i = start; i < end; i++)
            sumSq += samples[i] * (double)samples[i];
        return (float)Math.Sqrt(sumSq / count);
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

        var rawFloats = ConvertPcm16ToFloat(pcmSamples);
        var floats = await TrimSilenceWithVadOrRmsAsync(rawFloats, ct);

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
            _cachedVadFactory?.Dispose();
            _cachedVadFactory = null;
            _cachedVadPath = null;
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

        var rawNorm = GeminiInvoiceScannerService.NormalizeArabic(ArabicTimeFormatter.EnforceEuropeanDigits(transcript));
        var normalized = MergeCompoundArabicNumbers(rawNorm);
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
                            t is not ("فاتوره" or "فاتورة" or "جمعيه" or "جمعية" or "خارجي" or "خارجيه" or "خارجية" or "كرتونه" or "كرتونة" or "كراتين" or "علبه" or "علبة" or "علب" or "باكو" or "كيس" or "اكياس" or "قطعه" or "قطعة" or "قطع" or "ب" or "بسعر" or "سجل" or "اضف"))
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

    private static string MergeCompoundArabicNumbers(string normalized)
    {
        if (string.IsNullOrWhiteSpace(normalized)) return string.Empty;
        var tokens = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var merged = new List<string>(tokens.Length);

        for (int i = 0; i < tokens.Length; i++)
        {
            if (TryParseArabicOrNumericToken(tokens[i], out decimal acc))
            {
                int j = i + 1;
                while (j < tokens.Length)
                {
                    if (tokens[j] == "و" && j + 1 < tokens.Length && TryParseArabicOrNumericToken(tokens[j + 1], out decimal nextVal) && IsAdditiveArabicNumber(acc, nextVal))
                    {
                        acc += nextVal;
                        j += 2;
                    }
                    else if (tokens[j].StartsWith('و') && tokens[j].Length > 1 && TryParseArabicOrNumericToken(tokens[j][1..], out decimal gluedVal) && IsAdditiveArabicNumber(acc, gluedVal))
                    {
                        acc += gluedVal;
                        j += 1;
                    }
                    else if (tokens[j] is "الاف" or "تلاف" && acc >= 1m && acc <= 10m)
                    {
                        acc *= 1000m;
                        j += 1;
                    }
                    else
                    {
                        break;
                    }
                }
                merged.Add(acc.ToString("0.##", CultureInfo.InvariantCulture));
                i = j - 1;
            }
            else
            {
                merged.Add(tokens[i]);
            }
        }

        return string.Join(' ', merged);
    }

    private static bool IsAdditiveArabicNumber(decimal current, decimal next)
    {
        if (next is > 0m and < 1m) return true; // ونص / وربع
        if (current >= 100m && next > 0m && next < current) return true; // مية وخمسين، الف وميتين
        if (current is >= 1m and <= 9m && next is >= 20m and <= 90m) return true; // خمسة وعشرين
        return false;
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
