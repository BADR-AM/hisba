using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using BuffetManager.Core.Models;
using BuffetManager.Core.Services;

namespace BuffetManager.Core.OfflineAi;

public sealed record OfflineOcrExtractionResult(
    bool Success,
    string? RawJson,
    ScannedInvoiceResult? Parsed,
    int ConfidencePercent,
    string EngineLabel,
    string? WarningMessage);

public interface IOfflineInvoiceOcrService
{
    Task<OfflineOcrExtractionResult> TryExtractInvoiceOfflineAsync(
        string imagePath,
        IReadOnlyList<CatalogItem> catalogItems,
        IReadOnlyList<CatalogItemAlias>? aliases = null,
        IReadOnlyList<ItemCategory>? categories = null,
        CancellationToken ct = default);
}

/// <summary>
/// #28 بديل قراءة الفواتير المطبوعة أوفلاين (Ollama Vision أو تفريغ النصوص المطبوعة) مع تمييز مستوى الثقة للمراجعة.
/// </summary>
public sealed partial class LocalOcrInvoiceService : IOfflineInvoiceOcrService
{
    private readonly ModelManagerService _models;
    private readonly ILocalAiProvider _localAi;
    private readonly IPlatformTextOcrProvider? _platformOcr;

    public LocalOcrInvoiceService(
        ModelManagerService models,
        ILocalAiProvider localAi,
        IPlatformTextOcrProvider? platformOcr = null)
    {
        _models = models;
        _localAi = localAi;
        _platformOcr = platformOcr;
    }

    public async Task<OfflineOcrExtractionResult> TryExtractInvoiceOfflineAsync(
        string imagePath,
        IReadOnlyList<CatalogItem> catalogItems,
        IReadOnlyList<CatalogItemAlias>? aliases = null,
        IReadOnlyList<ItemCategory>? categories = null,
        CancellationToken ct = default)
    {
        var cfg = _models.LoadConfig();
        if (!cfg.EnableOfflineOcrFallback || string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
            return new OfflineOcrExtractionResult(false, null, null, 0, "Disabled", null);

        var ext = Path.GetExtension(imagePath).ToLowerInvariant();
        if (ext == ".pdf")
            return new OfflineOcrExtractionResult(false, null, null, 0, "OfflineOCR", "قراءة PDF غير مدعومة في مسار الرؤية المحلي.");

        var avail = await _localAi.CheckAvailabilityAsync(ct);
        var visionModel = avail.IsOllamaReachable
            ? avail.InstalledModels.FirstOrDefault(m =>
                string.Equals(m, cfg.OllamaVisionModel, StringComparison.OrdinalIgnoreCase) ||
                m.Contains("vl", StringComparison.OrdinalIgnoreCase) ||
                m.Contains("vision", StringComparison.OrdinalIgnoreCase) ||
                m.Contains("llava", StringComparison.OrdinalIgnoreCase))
            : null;

        if (avail.IsOllamaReachable && !string.IsNullOrWhiteSpace(visionModel))
        {
            try
            {
                string rawMime = ext switch
                {
                    ".png" => "image/png",
                    ".webp" => "image/webp",
                    ".bmp" => "image/bmp",
                    _ => "image/jpeg"
                };
                var rawBytes = await File.ReadAllBytesAsync(imagePath, ct);
                var (base64, _, _) = GeminiInvoiceScannerService.PrepareImageForAi(rawBytes, rawMime);

                var catalogHints = GeminiInvoiceScannerService.BuildPrioritizedCatalogHints(catalogItems, aliases, maxItems: 100);
                var systemPrompt =
                    "أنت قارئ فواتير أوفلاين دقيق. استخرج بيانات الفاتورة وأرجع JSON فقط مطابق لهذا الهيكل:\n" +
                    "{\"statementNumber\":null,\"receiptNumber\":null,\"invoiceDate\":\"yyyy-MM-dd\",\"suggestedSupplierName\":null,\"printedTotal\":0,\"handwrittenGrandTotal\":null," +
                    "\"lines\":[{\"itemName\":\"\",\"quantity\":1,\"unitCostPrice\":0,\"totalCost\":0,\"handwrittenTotalSellValue\":null,\"detectedUnitsPerPack\":1,\"isLikelyConsumable\":false,\"suggestedCategoryName\":null}]}\n" +
                    (string.IsNullOrEmpty(catalogHints) ? "" : $"أصناف معروفة: {catalogHints}");

                var reply = await _localAi.CompleteChatAsync(
                    systemPrompt,
                    "اقرأ الصورة واستخرج كل الأصناف والأسعار والإجمالي بصيغة JSON صالحة فقط.",
                    modelOverride: visionModel,
                    base64Images: [base64],
                    ct: ct);

                var cleanJson = ExtractJsonObject(reply);
                if (!string.IsNullOrWhiteSpace(cleanJson))
                {
                    var parsed = GeminiInvoiceScannerService.ParseAndMatchResponse(cleanJson, catalogItems, aliases, categories);
                    if (parsed.Lines.Count > 0)
                    {
                        int matchedCount = parsed.Lines.Count(l => l.MatchedCatalogItemId.HasValue);
                        int confidence = Math.Clamp(55 + (matchedCount * 35 / Math.Max(1, parsed.Lines.Count)), 45, 92);

                        return new OfflineOcrExtractionResult(
                            Success: true,
                            RawJson: cleanJson,
                            Parsed: parsed,
                            ConfidencePercent: confidence,
                            EngineLabel: $"Ollama Vision ({visionModel})",
                            WarningMessage: $"قراءة أوفلاين محلية (مستوى الثقة {confidence}%) — راجع الأسماء والأرقام قبل الاعتماد.");
                    }
                }
            }
            catch
            {
                // Fall through to Windows OCR when available
            }
        }

        if (_platformOcr is { IsSupported: true })
        {
            try
            {
                var extractedText = await _platformOcr.ExtractTextFromImageAsync(imagePath, ct);
                if (!string.IsNullOrWhiteSpace(extractedText))
                {
                    var parsedRes = ParsePrintedReceiptText(extractedText, catalogItems, aliases, categories);
                    if (parsedRes.Success && parsedRes.Parsed != null)
                    {
                        return parsedRes with
                        {
                            EngineLabel = "Windows OCR الأوفلاين",
                            WarningMessage = $"قراءة أوفلاين عبر Windows OCR (الثقة {parsedRes.ConfidencePercent}%) — راجع الأسماء والأرقام قبل الحفظ."
                        };
                    }
                }
            }
            catch (Exception ex)
            {
                return new OfflineOcrExtractionResult(false, null, null, 0, "Windows OCR الأوفلاين", ex.Message);
            }
        }

        return !avail.IsOllamaReachable
            ? new OfflineOcrExtractionResult(false, null, null, 0, "OfflineOCR", "خادم Ollama غير نشط ولم تُستخرج بنود واضحة عبر OCR المحلي.")
            : new OfflineOcrExtractionResult(false, null, null, 0, "NoVisionModel", "لا يوجد نموذج Vision مثبت على Ollama ولم تُستخرج بنود عبر OCR المحلي.");
    }

    /// <summary>
    /// تحليل نص فاتورة مطبوعة (OCR Text) وتحويله لبنود فاتورة منسقة متوافقة مع شاشة المراجعة.
    /// </summary>
    public static OfflineOcrExtractionResult ParsePrintedReceiptText(
        string rawText,
        IReadOnlyList<CatalogItem> catalogItems,
        IReadOnlyList<CatalogItemAlias>? aliases = null,
        IReadOnlyList<ItemCategory>? categories = null)
    {
        if (string.IsNullOrWhiteSpace(rawText))
            return new OfflineOcrExtractionResult(false, null, null, 0, "PrintedTextParser", "النص فارغ.");

        var normalizedText = ArabicTimeFormatter.EnforceEuropeanDigits(rawText);
        decimal? detectedTotal = null;
        string? detectedDate = null;
        var rawLines = new List<object>();

        foreach (var line in normalizedText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (detectedDate == null)
            {
                var dm = DatePattern().Match(line);
                if (dm.Success) detectedDate = dm.Value;
            }

            var normLine = GeminiInvoiceScannerService.NormalizeArabic(line);
            if (normLine.Contains("الاجمال") || normLine.Contains("total") || normLine.Contains("المطلوب"))
            {
                var nums = NumberPattern().Matches(line);
                if (nums.Count > 0 && decimal.TryParse(nums[^1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out var tot))
                    detectedTotal = tot;
                continue;
            }

            // نمط سطر مثل: "شيبسي عائلي 10 x 120 = 1200" أو "بيبسي كانز 5 110 550"
            var eqMatch = ExplicitEquationLinePattern().Match(line);
            if (eqMatch.Success &&
                TryDec(eqMatch.Groups["qty"].Value, out var q1) &&
                TryDec(eqMatch.Groups["cost"].Value, out var c1) &&
                TryDec(eqMatch.Groups["tot"].Value, out var t1) &&
                q1 > 0m)
            {
                var itemName = eqMatch.Groups["name"].Value.Trim(' ', '-', '*', ':', '|');
                if (!string.IsNullOrWhiteSpace(itemName))
                {
                    rawLines.Add(new
                    {
                        itemName,
                        quantity = q1,
                        unitCostPrice = c1,
                        totalCost = t1 > 0m ? t1 : Math.Round(q1 * c1, 2),
                        detectedUnitsPerPack = 1,
                        isLikelyConsumable = false
                    });
                    continue;
                }
            }

            var simpleMatch = NameThenNumbersPattern().Match(line);
            if (simpleMatch.Success &&
                TryDec(simpleMatch.Groups["qty"].Value, out var q2) &&
                TryDec(simpleMatch.Groups["last"].Value, out var lastNum) &&
                q2 > 0m && lastNum > 0m)
            {
                var itemName = simpleMatch.Groups["name"].Value.Trim(' ', '-', '*', ':', '|');
                if (itemName.Length >= 2)
                {
                    decimal unitCost = TryDec(simpleMatch.Groups["mid"].Value, out var midVal) && midVal > 0m
                        ? midVal
                        : Math.Round(lastNum / q2, 2);
                    decimal totalCost = simpleMatch.Groups["mid"].Success ? lastNum : Math.Round(q2 * unitCost, 2);

                    rawLines.Add(new
                    {
                        itemName,
                        quantity = q2,
                        unitCostPrice = unitCost,
                        totalCost,
                        detectedUnitsPerPack = 1,
                        isLikelyConsumable = false
                    });
                }
            }
        }

        if (rawLines.Count == 0)
            return new OfflineOcrExtractionResult(false, null, null, 0, "PrintedTextParser", "لم يتم التعرف على بنود أرقام داخل النص.");

        var payloadJson = JsonSerializer.Serialize(new
        {
            statementNumber = (string?)null,
            receiptNumber = (string?)null,
            invoiceDate = detectedDate,
            suggestedSupplierName = (string?)null,
            printedTotal = detectedTotal,
            handwrittenGrandTotal = (decimal?)null,
            lines = rawLines
        }, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

        var parsed = GeminiInvoiceScannerService.ParseAndMatchResponse(payloadJson, catalogItems, aliases, categories);
        int matchedCount = parsed.Lines.Count(l => l.MatchedCatalogItemId.HasValue);
        int confidence = Math.Clamp(50 + (matchedCount * 40 / Math.Max(1, parsed.Lines.Count)), 40, 90);

        return new OfflineOcrExtractionResult(
            Success: parsed.Lines.Count > 0,
            RawJson: payloadJson,
            Parsed: parsed,
            ConfidencePercent: confidence,
            EngineLabel: "PrintedTextOCR",
            WarningMessage: $"تفريغ فاتورة مطبوعة أوفلاين (الثقة {confidence}%) — راجع البنود قبل الحفظ.");
    }

    private static string? ExtractJsonObject(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        int start = raw.IndexOf('{');
        int end = raw.LastIndexOf('}');
        if (start < 0 || end <= start) return null;
        var candidate = raw[start..(end + 1)];
        try
        {
            using var _ = JsonDocument.Parse(candidate);
            return candidate;
        }
        catch
        {
            return null;
        }
    }

    private static bool TryDec(string s, out decimal val) =>
        decimal.TryParse(s.Replace(",", ""), NumberStyles.Any, CultureInfo.InvariantCulture, out val);

    [GeneratedRegex(@"\d{4}-\d{2}-\d{2}")]
    private static partial Regex DatePattern();

    [GeneratedRegex(@"\d+(?:[.,]\d+)?")]
    private static partial Regex NumberPattern();

    [GeneratedRegex(@"^(?<name>.+?)\s+(?<qty>\d+(?:\.\d+)?)\s*[xX×\*]\s*(?<cost>\d+(?:\.\d+)?)\s*=?\s*(?<tot>\d+(?:\.\d+)?)\s*$")]
    private static partial Regex ExplicitEquationLinePattern();

    [GeneratedRegex(@"^(?<name>.+?)\s+(?<qty>\d+(?:\.\d+)?)\s+(?:(?<mid>\d+(?:\.\d+)?)\s+)?(?<last>\d+(?:\.\d+)?)\s*$")]
    private static partial Regex NameThenNumbersPattern();
}
