using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using BuffetManager.Core.Models;

namespace BuffetManager.Core.Services;

public class ScannedInvoiceLine
{
    public string ItemName { get; set; } = string.Empty;
    public decimal Quantity { get; set; } = 1m;
    public decimal UnitCostPrice { get; set; }
    public decimal TotalCost { get; set; }
    public decimal? HandwrittenTotalSellValue { get; set; }
    public int DetectedUnitsPerPack { get; set; } = 1;
    public bool IsLikelyConsumable { get; set; }

    // Matched against local catalog
    public int? MatchedCatalogItemId { get; set; }
    public CatalogItem? MatchedCatalogItem { get; set; }
    public MatchConfidence Confidence { get; set; } = MatchConfidence.Unmatched;
}

public class ScannedInvoiceResult
{
    public string? StatementNumber { get; set; }
    public string? ReceiptNumber { get; set; }
    public DateTime? InvoiceDate { get; set; }
    public decimal? PrintedTotal { get; set; }
    public decimal? HandwrittenGrandTotal { get; set; }
    public List<ScannedInvoiceLine> Lines { get; set; } = new();
}

public class GeminiInvoiceScannerService
{
    private static readonly HttpClient SharedHttpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(60)
    };

    private static string GetMimeType(string filePath)
    {
        return Path.GetExtension(filePath).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".webp" => "image/webp",
            ".bmp" => "image/bmp",
            ".pdf" => "application/pdf",
            _ => "image/jpeg"
        };
    }

    public async Task<(bool Ok, string Message)> TestApiKeyAsync(string apiKey, string model = "gemini-2.5-flash")
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            return (false, "يرجى إدخال مفتاح Gemini API أولاً.");

        try
        {
            var cleanKey = apiKey.Trim();
            var url = $"https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent?key={Uri.EscapeDataString(cleanKey)}";
            var payload = new
            {
                contents = new[]
                {
                    new { parts = new object[] { new { text = "Reply with OK only." } } }
                }
            };

            using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            using var resp = await SharedHttpClient.PostAsync(url, content);
            var body = await resp.Content.ReadAsStringAsync();

            if (!resp.IsSuccessStatusCode)
            {
                return (false, $"فشل الاتصال ({(int)resp.StatusCode}): تأكد من صحة المفتاح والاتصال بالإنترنت.");
            }

            return (true, "تم التحقق من المفتاح بنجاح! الاتصال بـ Gemini AI جاهز.");
        }
        catch (Exception ex)
        {
            return (false, $"تعذر الاتصال بالإنترنت: {ex.Message}");
        }
    }

    public async Task<ScannedInvoiceResult> ScanInvoiceImageAsync(
        string imagePath,
        string apiKey,
        IReadOnlyList<CatalogItem> catalogItems,
        string model = "gemini-2.5-flash")
    {
        var textPayload = await ScanInvoiceToRawJsonAsync(imagePath, apiKey, catalogItems, model);
        return ParseAndMatchResponse(textPayload, catalogItems);
    }

    public async Task<string> ScanInvoiceToRawJsonAsync(
        string imagePath,
        string apiKey,
        IReadOnlyList<CatalogItem> catalogItems,
        string model = "gemini-2.5-flash",
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("لم يتم إعداد مفتاح Gemini API. أضفه من شاشة الإعدادات أولاً.");
        if (!File.Exists(imagePath))
            throw new FileNotFoundException("ملف صورة الفاتورة غير موجود.", imagePath);

        var bytes = await File.ReadAllBytesAsync(imagePath, cancellationToken);
        var base64 = Convert.ToBase64String(bytes);
        var mime = GetMimeType(imagePath);

        var catalogHints = catalogItems.Count > 0
            ? string.Join(" | ", catalogItems.Take(60).Select(c => c.Name))
            : "";

        var prompt =
            "اقرأ فاتورة المبيعات/المشتريات المرفقة بدقة تامة (بما في ذلك الأرقام المطبوعة والأرقام العربية/الهندية المكتوبة بخط اليد بالقلم الأزرق أو الجاف).\n" +
            "أرجع النتيجة بصيغة JSON فقط بدون أي نص إضافي.\n" +
            "انتبه:\n" +
            "- `quantity`: الكمية المطبوعة.\n" +
            "- `unitCostPrice`: سعر الوحدة المطبوع، وإذا لم يظهر احسبه من القيمة/الكمية.\n" +
            "- `totalCost`: القيمة الإجمالية المطبوعة للسطر.\n" +
            "- `handwrittenTotalSellValue`: الرقم المكتوب بخط اليد أمام أو أسفل السطر (وهو السعر الإجمالي شامل الربح مثل ٩٠٠ أو ١٨٠٠ أو ١٥٦٠)، وإذا لم يوجد رقم مكتوب بخط اليد لهذا السطر اجعله null.\n" +
            "- `isLikelyConsumable`: true إذا كان الصنف خامة/مستلزم تشغيل بدون سعر بيع مستقل (مثل كوب شاي، سكر أبيض، كوب للإندومي، ملعقة/شوكة للإندومي) ولم يُكتب أمامه رقم بيع يدوي.\n" +
            "- `detectedUnitsPerPack`: عدد الوحدات داخل الكرتونة/البالتة إن ذُكر في الاسم (مثل 24 في -24ك، أو 100 في 100فتلة، أو 44 في 44 كيس)، وإلا 1.\n" +
            "- `invoiceDate`: بصيغة yyyy-MM-dd إن وُجد.\n" +
            (string.IsNullOrEmpty(catalogHints) ? "" : $"أسماء الأصناف المعتادة في البوفيه للاستئناس: {catalogHints}");

        var requestBody = new
        {
            contents = new[]
            {
                new
                {
                    parts = new object[]
                    {
                        new { text = prompt },
                        new
                        {
                            inline_data = new
                            {
                                mime_type = mime,
                                data = base64
                            }
                        }
                    }
                }
            },
            generationConfig = new
            {
                temperature = 0.1,
                responseMimeType = "application/json",
                responseSchema = new
                {
                    type = "OBJECT",
                    properties = new
                    {
                        statementNumber = new { type = "STRING", nullable = true },
                        receiptNumber = new { type = "STRING", nullable = true },
                        invoiceDate = new { type = "STRING", nullable = true },
                        printedTotal = new { type = "NUMBER", nullable = true },
                        handwrittenGrandTotal = new { type = "NUMBER", nullable = true },
                        lines = new
                        {
                            type = "ARRAY",
                            items = new
                            {
                                type = "OBJECT",
                                properties = new
                                {
                                    itemName = new { type = "STRING" },
                                    quantity = new { type = "NUMBER" },
                                    unitCostPrice = new { type = "NUMBER" },
                                    totalCost = new { type = "NUMBER" },
                                    handwrittenTotalSellValue = new { type = "NUMBER", nullable = true },
                                    detectedUnitsPerPack = new { type = "INTEGER" },
                                    isLikelyConsumable = new { type = "BOOLEAN" }
                                },
                                required = new[] { "itemName", "quantity", "unitCostPrice", "totalCost" }
                            }
                        }
                    },
                    required = new[] { "lines" }
                }
            }
        };

        var cleanKey = apiKey.Trim();
        var url = $"https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent?key={Uri.EscapeDataString(cleanKey)}";

        using var content = new StringContent(JsonSerializer.Serialize(requestBody), Encoding.UTF8, "application/json");
        using var resp = await SharedHttpClient.PostAsync(url, content, cancellationToken);
        var rawJson = await resp.Content.ReadAsStringAsync(cancellationToken);

        if (!resp.IsSuccessStatusCode)
        {
            int code = (int)resp.StatusCode;
            throw new HttpRequestException($"تعذر تحليل الفاتورة عبر Gemini ({code}). تأكد من صلاحية المفتاح أو جرب مرة أخرى.", null, resp.StatusCode);
        }

        return ExtractCandidateText(rawJson);
    }

    public static string ExtractCandidateText(string geminiEnvelopeJson)
    {
        using var doc = JsonDocument.Parse(geminiEnvelopeJson);
        var root = doc.RootElement;
        if (root.TryGetProperty("candidates", out var candidates) && candidates.GetArrayLength() > 0)
        {
            var first = candidates[0];
            if (first.TryGetProperty("content", out var content) &&
                content.TryGetProperty("parts", out var parts) &&
                parts.GetArrayLength() > 0)
            {
                foreach (var part in parts.EnumerateArray())
                {
                    if (part.TryGetProperty("text", out var textEl))
                    {
                        var text = textEl.GetString() ?? "{}";
                        return StripMarkdownCodeFences(text);
                    }
                }
            }
        }
        throw new InvalidOperationException("لم يُرجع نموذج الذكاء الاصطناعي بيانات مفهومة للفاتورة.");
    }

    public static ScannedInvoiceResult ParseAndMatchResponse(string jsonPayload, IReadOnlyList<CatalogItem> catalogItems)
    {
        var clean = StripMarkdownCodeFences(jsonPayload);
        var dto = JsonSerializer.Deserialize<GeminiInvoiceJsonDto>(clean, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        }) ?? new GeminiInvoiceJsonDto();

        var result = new ScannedInvoiceResult
        {
            StatementNumber = dto.StatementNumber,
            ReceiptNumber = dto.ReceiptNumber,
            PrintedTotal = dto.PrintedTotal,
            HandwrittenGrandTotal = dto.HandwrittenGrandTotal
        };

        if (DateTime.TryParse(dto.InvoiceDate, out var parsedDate))
            result.InvoiceDate = parsedDate.Date;

        foreach (var l in dto.Lines ?? new List<GeminiLineJsonDto>())
        {
            var qty = l.Quantity > 0 ? l.Quantity : 1m;
            var unitCost = l.UnitCostPrice > 0 ? l.UnitCostPrice : (qty > 0 ? Math.Round(l.TotalCost / qty, 2) : 0m);
            var totalCost = l.TotalCost > 0 ? l.TotalCost : Math.Round(qty * unitCost, 2);

            var (matched, confidence) = FindBestCatalogMatchWithConfidence(l.ItemName, catalogItems);
            result.Lines.Add(new ScannedInvoiceLine
            {
                ItemName = matched?.Name ?? l.ItemName.Trim(),
                Quantity = qty,
                UnitCostPrice = unitCost,
                TotalCost = totalCost,
                HandwrittenTotalSellValue = l.HandwrittenTotalSellValue,
                DetectedUnitsPerPack = Math.Max(1, l.DetectedUnitsPerPack > 0 ? l.DetectedUnitsPerPack : (matched?.UnitsPerPack ?? 1)),
                IsLikelyConsumable = l.IsLikelyConsumable || (matched?.PricingMode == PricingMode.ConsumableZero && l.HandwrittenTotalSellValue is null or <= 0),
                MatchedCatalogItemId = matched?.Id,
                MatchedCatalogItem = matched,
                Confidence = confidence
            });
        }

        return result;
    }

    public static CatalogItem? FindBestCatalogMatch(string rawName, IReadOnlyList<CatalogItem> catalogItems) =>
        FindBestCatalogMatchWithConfidence(rawName, catalogItems).Item;

    public static (CatalogItem? Item, MatchConfidence Confidence) FindBestCatalogMatchWithConfidence(
        string rawName,
        IReadOnlyList<CatalogItem> catalogItems)
    {
        if (string.IsNullOrWhiteSpace(rawName) || catalogItems.Count == 0)
            return (null, MatchConfidence.Unmatched);

        var normInput = NormalizeArabic(rawName);
        if (string.IsNullOrEmpty(normInput))
            return (null, MatchConfidence.Unmatched);

        // 1. Exact normalized match
        foreach (var item in catalogItems)
        {
            if (NormalizeArabic(item.Name) == normInput)
                return (item, MatchConfidence.High);
        }

        // 2. Containment or token overlap score
        var inputTokens = normInput.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        CatalogItem? best = null;
        double bestScore = 0;

        foreach (var item in catalogItems)
        {
            var normItem = NormalizeArabic(item.Name);
            if (string.IsNullOrEmpty(normItem)) continue;

            if (normItem.Contains(normInput, StringComparison.Ordinal) || normInput.Contains(normItem, StringComparison.Ordinal))
            {
                double lenRatio = (double)Math.Min(normItem.Length, normInput.Length) / Math.Max(normItem.Length, normInput.Length);
                return (item, lenRatio >= 0.7 ? MatchConfidence.High : MatchConfidence.Low);
            }

            var itemTokens = normItem.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (itemTokens.Length == 0 || inputTokens.Length == 0) continue;

            int overlap = inputTokens.Count(t => itemTokens.Any(it => it == t || (t.Length >= 3 && (it.Contains(t, StringComparison.Ordinal) || t.Contains(it, StringComparison.Ordinal)))));
            double score = (double)overlap / Math.Max(inputTokens.Length, itemTokens.Length);
            if (score > bestScore && score >= 0.40)
            {
                bestScore = score;
                best = item;
            }
        }

        if (best == null)
            return (null, MatchConfidence.Unmatched);

        return (best, bestScore >= 0.78 ? MatchConfidence.High : MatchConfidence.Low);
    }

    public static string NormalizeArabic(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text.Trim())
        {
            // Remove Arabic diacritics
            if (ch is >= '\u064B' and <= '\u065F' or '\u0670') continue;

            char c = ch switch
            {
                'أ' or 'إ' or 'آ' => 'ا',
                'ى' => 'ي',
                'ة' => 'ه',
                'ؤ' => 'و',
                'ئ' => 'ي',
                '-' or '_' or '/' or '.' => ' ',
                _ => char.ToLowerInvariant(ch)
            };
            sb.Append(c);
        }
        return string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    private static string StripMarkdownCodeFences(string text)
    {
        var t = text.Trim();
        if (t.StartsWith("```"))
        {
            var firstNewline = t.IndexOf('\n');
            if (firstNewline >= 0) t = t[(firstNewline + 1)..];
            if (t.EndsWith("```")) t = t[..^3];
        }
        return t.Trim();
    }

    private class GeminiInvoiceJsonDto
    {
        public string? StatementNumber { get; set; }
        public string? ReceiptNumber { get; set; }
        public string? InvoiceDate { get; set; }
        public decimal? PrintedTotal { get; set; }
        public decimal? HandwrittenGrandTotal { get; set; }
        public List<GeminiLineJsonDto>? Lines { get; set; }
    }

    private class GeminiLineJsonDto
    {
        public string ItemName { get; set; } = string.Empty;
        public decimal Quantity { get; set; }
        public decimal UnitCostPrice { get; set; }
        public decimal TotalCost { get; set; }
        public decimal? HandwrittenTotalSellValue { get; set; }
        public int DetectedUnitsPerPack { get; set; }
        public bool IsLikelyConsumable { get; set; }
    }
}
