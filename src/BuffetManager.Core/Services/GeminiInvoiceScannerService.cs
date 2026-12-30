using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using BuffetManager.Core.Models;
using SkiaSharp;

namespace BuffetManager.Core.Services;

public class ScannedInvoiceLine
{
    public string RawExtractedName { get; set; } = string.Empty;
    public string ItemName { get; set; } = string.Empty;
    public decimal Quantity { get; set; } = 1m;
    public decimal UnitCostPrice { get; set; }
    public decimal TotalCost { get; set; }
    public decimal? HandwrittenTotalSellValue { get; set; }
    public int DetectedUnitsPerPack { get; set; } = 1;
    public bool IsLikelyConsumable { get; set; }
    public string? SuggestedCategoryName { get; set; }
    public int? SuggestedCategoryId { get; set; }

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
    public string? SuggestedSupplierName { get; set; }
    public decimal? PrintedTotal { get; set; }
    public decimal? HandwrittenGrandTotal { get; set; }
    public List<ScannedInvoiceLine> Lines { get; set; } = new();
}

public sealed record GeminiKeyTestResult(
    bool Ok,
    string Message,
    string EffectiveModel,
    IReadOnlyList<string> DiscoveredModels);

public sealed record GeminiModelsListResult(
    bool Ok,
    IReadOnlyList<string> Models,
    System.Net.HttpStatusCode? StatusCode,
    string? ErrorMessage);

public sealed record RawScanExecutionResult(
    string RawJson,
    string EffectiveModel,
    bool SwitchedFromRetiredModel);

public sealed record ScannedInvoiceWithModelInfo(
    ScannedInvoiceResult Result,
    string EffectiveModel,
    bool SwitchedFromRetiredModel);

public class GeminiInvoiceScannerService
{
    public const string DefaultModel = "gemini-3.8-flash";

    public static readonly IReadOnlyList<string> RecommendedModels = new[]
    {
        "gemini-3.8-flash",
        "gemini-4-hydrogen",
        "gemini-3.6-flash",
        "gemini-3.5-flash-lite",
        "gemini-3.1-flash-lite",
        "gemini-2.5-flash-lite"
    };

    private static readonly HashSet<string> RetiredModels = new(StringComparer.OrdinalIgnoreCase)
    {
        "gemini-1.5-flash",
        "gemini-1.5-flash-001",
        "gemini-1.5-flash-002",
        "gemini-1.5-flash-8b",
        "gemini-1.5-pro",
        "gemini-1.5-pro-001",
        "gemini-1.5-pro-002",
        "gemini-2.0-flash",
        "gemini-2.0-flash-001",
        "gemini-2.0-flash-lite",
        "gemini-2.0-flash-lite-001",
        "gemini-2.5-flash"
    };

    private static readonly HttpClient DefaultSharedHttpClient = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(10)
    })
    {
        Timeout = TimeSpan.FromSeconds(60)
    };

    private readonly HttpClient _http;

    public GeminiInvoiceScannerService(HttpClient? httpClient = null)
    {
        _http = httpClient ?? DefaultSharedHttpClient;
    }

    private HttpClient SharedHttpClient => _http;

    public static string NormalizeModelName(string? model)
    {
        if (string.IsNullOrWhiteSpace(model))
            return DefaultModel;

        var trimmed = model.Trim();
        if (trimmed.StartsWith("models/", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed["models/".Length..].Trim();

        return string.IsNullOrWhiteSpace(trimmed) ? DefaultModel : trimmed;
    }

    public static bool IsRetiredModel(string? model)
    {
        var clean = NormalizeModelName(model);
        return RetiredModels.Contains(clean);
    }

    public static string UpgradeRetiredOrDefaultModel(string? model)
    {
        var clean = NormalizeModelName(model);
        return RetiredModels.Contains(clean) ? DefaultModel : clean;
    }

    public static bool ShouldFallbackOnStatus(System.Net.HttpStatusCode? statusCode)
    {
        return statusCode is System.Net.HttpStatusCode.NotFound
            or System.Net.HttpStatusCode.TooManyRequests
            or System.Net.HttpStatusCode.InternalServerError
            or System.Net.HttpStatusCode.BadGateway
            or System.Net.HttpStatusCode.ServiceUnavailable
            or System.Net.HttpStatusCode.GatewayTimeout;
    }

    public static string? ExtractApiErrorMessage(string? rawBody)
    {
        if (string.IsNullOrWhiteSpace(rawBody))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(rawBody);
            if (doc.RootElement.TryGetProperty("error", out var err) &&
                err.TryGetProperty("message", out var msgEl) &&
                msgEl.ValueKind == JsonValueKind.String)
            {
                return msgEl.GetString();
            }
        }
        catch
        {
            // Ignore malformed JSON error payload
        }

        var singleLine = rawBody.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return singleLine.Length > 220 ? singleLine[..220] + "..." : singleLine;
    }

    public static IReadOnlyList<string> ParseAvailableModelsJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return Array.Empty<string>();

        var allGeminiGenerateModels = new List<string>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("models", out var modelsArr) ||
                modelsArr.ValueKind != JsonValueKind.Array)
                return Array.Empty<string>();

            foreach (var item in modelsArr.EnumerateArray())
            {
                if (!item.TryGetProperty("name", out var nameEl) ||
                    nameEl.ValueKind != JsonValueKind.String)
                    continue;

                var supportsGenerate = false;
                if (item.TryGetProperty("supportedGenerationMethods", out var methodsEl) &&
                    methodsEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var m in methodsEl.EnumerateArray())
                    {
                        if (string.Equals(m.GetString(), "generateContent", StringComparison.OrdinalIgnoreCase))
                        {
                            supportsGenerate = true;
                            break;
                        }
                    }
                }

                if (!supportsGenerate)
                    continue;

                var clean = NormalizeModelName(nameEl.GetString());
                if (!clean.StartsWith("gemini-", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (clean.Contains("embedding", StringComparison.OrdinalIgnoreCase) ||
                    clean.Contains("tts", StringComparison.OrdinalIgnoreCase) ||
                    clean.Contains("native-audio", StringComparison.OrdinalIgnoreCase) ||
                    clean.Contains("robotics", StringComparison.OrdinalIgnoreCase) ||
                    clean.Contains("computer-use", StringComparison.OrdinalIgnoreCase) ||
                    clean.Contains("deep-research", StringComparison.OrdinalIgnoreCase) ||
                    clean.Contains("image-generation", StringComparison.OrdinalIgnoreCase))
                    continue;

                allGeminiGenerateModels.Add(clean);
            }
        }
        catch
        {
            return Array.Empty<string>();
        }

        var distinct = allGeminiGenerateModels
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var activeOnly = distinct.Where(m => !RetiredModels.Contains(m)).ToList();
        var pool = activeOnly.Count > 0 ? activeOnly : distinct;

        return pool
            .OrderBy(GetModelSortPriority)
            .ThenByDescending(m => m, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static int GetModelSortPriority(string modelName)
    {
        for (int i = 0; i < RecommendedModels.Count; i++)
        {
            if (string.Equals(RecommendedModels[i], modelName, StringComparison.OrdinalIgnoreCase))
                return i;
        }

        if (modelName.Contains("gemini-4", StringComparison.OrdinalIgnoreCase))
            return 20;
        if (modelName.Contains("gemini-3", StringComparison.OrdinalIgnoreCase) && modelName.Contains("flash", StringComparison.OrdinalIgnoreCase))
            return 30;
        if (modelName.Contains("flash", StringComparison.OrdinalIgnoreCase))
            return 40;
        if (modelName.Contains("pro", StringComparison.OrdinalIgnoreCase))
            return 50;

        return 100;
    }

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

    public async Task<GeminiModelsListResult> ListAvailableModelsAsync(
        string apiKey,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            return new GeminiModelsListResult(false, Array.Empty<string>(), null, "يرجى إدخال مفتاح Gemini API أولاً.");

        var cleanKey = apiKey.Trim();
        var collected = new List<string>();
        string? pageToken = null;

        try
        {
            for (int page = 0; page < 3; page++)
            {
                var url = "https://generativelanguage.googleapis.com/v1beta/models?pageSize=100";
                if (!string.IsNullOrWhiteSpace(pageToken))
                    url += $"&pageToken={Uri.EscapeDataString(pageToken)}";

                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.TryAddWithoutValidation("x-goog-api-key", cleanKey);
                using var resp = await SharedHttpClient.SendAsync(req, cancellationToken);
                var body = await resp.Content.ReadAsStringAsync(cancellationToken);

                if (!resp.IsSuccessStatusCode)
                {
                    var err = ExtractApiErrorMessage(body);
                    return new GeminiModelsListResult(false, Array.Empty<string>(), resp.StatusCode, err);
                }

                collected.AddRange(ParseAvailableModelsJson(body));

                pageToken = null;
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    if (doc.RootElement.TryGetProperty("nextPageToken", out var nextEl) &&
                        nextEl.ValueKind == JsonValueKind.String)
                    {
                        pageToken = nextEl.GetString();
                    }
                }
                catch
                {
                    pageToken = null;
                }

                if (string.IsNullOrWhiteSpace(pageToken))
                    break;
            }

            var merged = collected
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(GetModelSortPriority)
                .ThenByDescending(m => m, StringComparer.OrdinalIgnoreCase)
                .ToList();

            return new GeminiModelsListResult(true, merged, System.Net.HttpStatusCode.OK, null);
        }
        catch (Exception ex)
        {
            return new GeminiModelsListResult(false, Array.Empty<string>(), null, ex.Message);
        }
    }

    public async Task<(bool Ok, string Message)> TestApiKeyAsync(
        string apiKey,
        string model = DefaultModel,
        CancellationToken cancellationToken = default)
    {
        var result = await TestAndResolveModelAsync(apiKey, model, cancellationToken);
        return (result.Ok, result.Message);
    }

    public async Task<GeminiKeyTestResult> TestAndResolveModelAsync(
        string apiKey,
        string model = DefaultModel,
        CancellationToken cancellationToken = default)
    {
        var requested = NormalizeModelName(model);
        if (string.IsNullOrWhiteSpace(apiKey))
            return new GeminiKeyTestResult(false, "يرجى إدخال مفتاح Gemini API أولاً.", UpgradeRetiredOrDefaultModel(requested), RecommendedModels);

        var cleanKey = apiKey.Trim();
        var listResult = await ListAvailableModelsAsync(cleanKey, cancellationToken);

        if (!listResult.Ok && listResult.StatusCode is System.Net.HttpStatusCode.BadRequest
                or System.Net.HttpStatusCode.Unauthorized
                or System.Net.HttpStatusCode.Forbidden)
        {
            var errDetail = string.IsNullOrWhiteSpace(listResult.ErrorMessage) ? "تأكد من صحة المفتاح وصلاحياته." : listResult.ErrorMessage;
            return new GeminiKeyTestResult(
                false,
                $"فشل التحقق من المفتاح ({(int)listResult.StatusCode.Value}): {errDetail}",
                UpgradeRetiredOrDefaultModel(requested),
                RecommendedModels);
        }

        var discovered = listResult.Ok && listResult.Models.Count > 0
            ? listResult.Models
            : Array.Empty<string>();

        var candidates = new List<string>();
        void AddCandidate(string candidate)
        {
            var clean = NormalizeModelName(candidate);
            if (!candidates.Contains(clean, StringComparer.OrdinalIgnoreCase))
                candidates.Add(clean);
        }

        if (discovered.Count > 0)
        {
            if (!IsRetiredModel(requested) && discovered.Contains(requested, StringComparer.OrdinalIgnoreCase))
                AddCandidate(requested);

            foreach (var d in discovered)
                AddCandidate(d);
        }
        else
        {
            AddCandidate(UpgradeRetiredOrDefaultModel(requested));
            foreach (var rec in RecommendedModels)
                AddCandidate(rec);
        }

        var payloadJson = JsonSerializer.Serialize(new
        {
            contents = new[]
            {
                new { parts = new object[] { new { text = "Reply with OK only." } } }
            }
        });

        System.Net.HttpStatusCode? lastCode = null;
        string? lastError = null;
        string lastTried = candidates.FirstOrDefault() ?? DefaultModel;

        foreach (var candidate in candidates.Take(4))
        {
            lastTried = candidate;
            try
            {
                var url = $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(candidate)}:generateContent";
                using var req = new HttpRequestMessage(HttpMethod.Post, url);
                req.Headers.TryAddWithoutValidation("x-goog-api-key", cleanKey);
                req.Content = new StringContent(payloadJson, Encoding.UTF8, "application/json");
                using var resp = await SharedHttpClient.SendAsync(req, cancellationToken);
                var body = await resp.Content.ReadAsStringAsync(cancellationToken);

                if (resp.IsSuccessStatusCode)
                {
                    var dropdownModels = (discovered.Count > 0 ? discovered : RecommendedModels)
                        .Append(candidate)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .OrderBy(GetModelSortPriority)
                        .ThenByDescending(m => m, StringComparer.OrdinalIgnoreCase)
                        .ToList();

                    var switched = !string.Equals(candidate, requested, StringComparison.OrdinalIgnoreCase);
                    var msg = switched
                        ? $"تم التحقق من المفتاح بنجاح! تم التبديل تلقائياً إلى الموديل المتاح ({candidate})."
                        : $"تم التحقق من المفتاح بنجاح! الاتصال بالموديل ({candidate}) جاهز.";

                    return new GeminiKeyTestResult(true, msg, candidate, dropdownModels);
                }

                lastCode = resp.StatusCode;
                lastError = ExtractApiErrorMessage(body);

                if (ShouldFallbackOnStatus(resp.StatusCode))
                    continue;

                break;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                lastError = $"تعذر الاتصال بالإنترنت: {ex.Message}";
                continue;
            }
        }

        var codeStr = lastCode.HasValue ? ((int)lastCode.Value).ToString() : "Error";
        var reason = string.IsNullOrWhiteSpace(lastError)
            ? "تأكد من صحة المفتاح والاتصال بالإنترنت أو اختر موديلاً من القائمة المحدّثة."
            : lastError;

        return new GeminiKeyTestResult(
            false,
            $"فشل الاتصال ({codeStr}) بالموديل {lastTried}: {reason}",
            lastTried,
            discovered.Count > 0 ? discovered : RecommendedModels);
    }

    public static (string Base64, string MimeType, bool WasCompressed) PrepareImageForAi(byte[] rawBytes, string rawMime)
    {
        if (rawBytes.Length == 0 ||
            rawMime.Equals("application/pdf", StringComparison.OrdinalIgnoreCase) ||
            !rawMime.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            return (Convert.ToBase64String(rawBytes), rawMime, false);
        }

        const int maxDim = 1600;
        const int maxDirectBytes = 900 * 1024;
        const long maxInputPixels = 50_000_000L;
        bool mustTranscode = rawMime.Equals("image/bmp", StringComparison.OrdinalIgnoreCase);
        try
        {
            var origin = SKEncodedOrigin.TopLeft;
            bool exceedsPixelCap = false;
            SKBitmap? decoded = null;
            using (var ms = new MemoryStream(rawBytes, writable: false))
            using (var codec = SKCodec.Create(ms))
            {
                if (codec == null)
                    throw new InvalidOperationException("تعذر قراءة بيانات الصورة المرفقة؛ تأكد من أنها صورة صالحة (JPG / PNG / WEBP).");
                var info = codec.Info;
                if (info.Width <= 0 || info.Height <= 0)
                    throw new InvalidOperationException("أبعاد الصورة غير صالحة.");
                origin = codec.EncodedOrigin;
                exceedsPixelCap = (long)info.Width * info.Height > maxInputPixels;
                if (exceedsPixelCap)
                {
                    var scale = Math.Min((float)maxDim / info.Width, (float)maxDim / info.Height);
                    var scaledDim = codec.GetScaledDimensions(scale);
                    if (scaledDim.Width <= 0 || scaledDim.Height <= 0 || (long)scaledDim.Width * scaledDim.Height > maxInputPixels)
                        throw new InvalidOperationException("أبعاد الصورة تتجاوز الحد الأقصى المسموح (50 ميجابكسل).");
                    decoded = SKBitmap.Decode(codec, new SKImageInfo(scaledDim.Width, scaledDim.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
                }
            }

            decoded ??= SKBitmap.Decode(rawBytes);
            if (decoded == null || decoded.Width <= 0 || decoded.Height <= 0)
                throw new InvalidOperationException("تعذر فك ضغط الصورة المرفقة.");

            using var decodedScope = decoded;
            SKBitmap oriented = ApplyExifOrientation(decoded, origin);
            bool hasExifTransform = !ReferenceEquals(oriented, decoded);
            try
            {
                bool needsResize = oriented.Width > maxDim || oriented.Height > maxDim;
                if (!mustTranscode && !exceedsPixelCap && !hasExifTransform && !needsResize && rawBytes.Length <= maxDirectBytes)
                    return (Convert.ToBase64String(rawBytes), rawMime, false);

                SKBitmap targetBitmap = oriented;
                SKBitmap? resized = null;
                try
                {
                    if (needsResize)
                    {
                        var scale = Math.Min((double)maxDim / oriented.Width, (double)maxDim / oriented.Height);
                        var newW = Math.Max(1, (int)Math.Round(oriented.Width * scale));
                        var newH = Math.Max(1, (int)Math.Round(oriented.Height * scale));
                        resized = oriented.Resize(
                            new SKImageInfo(newW, newH),
                            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
                        if (resized != null)
                            targetBitmap = resized;
                    }

                    using var image = SKImage.FromBitmap(targetBitmap);
                    using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, 82);
                    if (encoded == null)
                        return (Convert.ToBase64String(rawBytes), rawMime, false);

                    var outBytes = encoded.ToArray();
                    if (!mustTranscode && !exceedsPixelCap && !hasExifTransform && !needsResize && outBytes.Length >= rawBytes.Length)
                        return (Convert.ToBase64String(rawBytes), rawMime, false);

                    return (Convert.ToBase64String(outBytes), "image/jpeg", true);
                }
                finally
                {
                    resized?.Dispose();
                }
            }
            finally
            {
                if (hasExifTransform)
                    oriented.Dispose();
            }
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch
        {
            if (mustTranscode)
                throw new InvalidOperationException("تعذر تحويل صورة BMP المرفقة؛ يُرجى حفظها بصيغة JPG أو PNG.");
            return (Convert.ToBase64String(rawBytes), rawMime, false);
        }
    }

    private static SKBitmap ApplyExifOrientation(SKBitmap src, SKEncodedOrigin origin)
    {
        if (origin == SKEncodedOrigin.TopLeft || origin == SKEncodedOrigin.Default)
            return src;

        bool swapAxes = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop
            or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        int outW = swapAxes ? src.Height : src.Width;
        int outH = swapAxes ? src.Width : src.Height;

        var rotated = new SKBitmap(new SKImageInfo(outW, outH, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(rotated))
        {
            switch (origin)
            {
                case SKEncodedOrigin.TopRight:
                    canvas.Scale(-1, 1, outW / 2f, 0);
                    break;
                case SKEncodedOrigin.BottomRight:
                    canvas.RotateDegrees(180, outW / 2f, outH / 2f);
                    break;
                case SKEncodedOrigin.BottomLeft:
                    canvas.Scale(1, -1, 0, outH / 2f);
                    break;
                case SKEncodedOrigin.LeftTop:
                    canvas.Translate(outW, 0);
                    canvas.Scale(-1, 1);
                    canvas.RotateDegrees(90);
                    break;
                case SKEncodedOrigin.RightTop:
                    canvas.Translate(outW, 0);
                    canvas.RotateDegrees(90);
                    break;
                case SKEncodedOrigin.RightBottom:
                    canvas.Translate(outW, outH);
                    canvas.Scale(-1, 1);
                    canvas.RotateDegrees(270);
                    break;
                case SKEncodedOrigin.LeftBottom:
                    canvas.Translate(0, outH);
                    canvas.RotateDegrees(270);
                    break;
            }
            canvas.DrawBitmap(src, 0, 0);
        }
        return rotated;
    }

    public static string BuildPrioritizedCatalogHints(
        IReadOnlyList<CatalogItem> catalogItems,
        IReadOnlyList<CatalogItemAlias>? aliases = null,
        int maxItems = 140)
    {
        if (catalogItems.Count == 0 || maxItems <= 0)
            return string.Empty;

        var aliasCounts = aliases != null
            ? aliases.GroupBy(a => a.CatalogItemId).ToDictionary(g => g.Key, g => g.Sum(x => Math.Max(1, x.UsageCount)))
            : new Dictionary<int, int>();

        var prioritized = catalogItems
            .Where(c => c.IsActive && !string.IsNullOrWhiteSpace(c.Name))
            .OrderByDescending(c => aliasCounts.GetValueOrDefault(c.Id, 0))
            .ThenBy(c => c.Name, StringComparer.Ordinal)
            .Take(maxItems)
            .Select(c => c.Name.Trim());

        return string.Join(" | ", prioritized);
    }

    public async Task<ScannedInvoiceResult> ScanInvoiceImageAsync(
        string imagePath,
        string apiKey,
        IReadOnlyList<CatalogItem> catalogItems,
        string model = DefaultModel,
        IReadOnlyList<CatalogItemAlias>? aliases = null,
        IReadOnlyList<ItemCategory>? categories = null,
        CancellationToken cancellationToken = default)
    {
        var res = await ScanInvoiceImageWithModelInfoAsync(imagePath, apiKey, catalogItems, model, aliases, categories, cancellationToken);
        return res.Result;
    }

    public async Task<ScannedInvoiceWithModelInfo> ScanInvoiceImageWithModelInfoAsync(
        string imagePath,
        string apiKey,
        IReadOnlyList<CatalogItem> catalogItems,
        string model = DefaultModel,
        IReadOnlyList<CatalogItemAlias>? aliases = null,
        IReadOnlyList<ItemCategory>? categories = null,
        CancellationToken cancellationToken = default)
    {
        var raw = await ScanInvoiceToRawJsonWithModelInfoAsync(imagePath, apiKey, catalogItems, model, cancellationToken, aliases, categories);
        var parsed = ParseAndMatchResponse(raw.RawJson, catalogItems, aliases, categories);
        return new ScannedInvoiceWithModelInfo(parsed, raw.EffectiveModel, raw.SwitchedFromRetiredModel);
    }

    public async Task<string> ScanInvoiceToRawJsonAsync(
        string imagePath,
        string apiKey,
        IReadOnlyList<CatalogItem> catalogItems,
        string model = DefaultModel,
        CancellationToken cancellationToken = default,
        IReadOnlyList<CatalogItemAlias>? aliases = null,
        IReadOnlyList<ItemCategory>? categories = null)
    {
        var res = await ScanInvoiceToRawJsonWithModelInfoAsync(imagePath, apiKey, catalogItems, model, cancellationToken, aliases, categories);
        return res.RawJson;
    }

    public async Task<RawScanExecutionResult> ScanInvoiceToRawJsonWithModelInfoAsync(
        string imagePath,
        string apiKey,
        IReadOnlyList<CatalogItem> catalogItems,
        string model = DefaultModel,
        CancellationToken cancellationToken = default,
        IReadOnlyList<CatalogItemAlias>? aliases = null,
        IReadOnlyList<ItemCategory>? categories = null)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("لم يتم إعداد مفتاح Gemini API. أضفه من شاشة الإعدادات أولاً.");
        if (!File.Exists(imagePath))
            throw new FileNotFoundException("ملف صورة الفاتورة غير موجود.", imagePath);

        var rawMime = GetMimeType(imagePath);
        if (new FileInfo(imagePath).Length > 18L * 1024 * 1024)
        {
            throw new InvalidOperationException("حجم الملف يتجاوز الحد المسموح للإرسال المباشر (18 ميجابايت).");
        }
        var rawBytes = await File.ReadAllBytesAsync(imagePath, cancellationToken);
        var (base64, mime, _) = PrepareImageForAi(rawBytes, rawMime);

        var catalogHints = BuildPrioritizedCatalogHints(catalogItems, aliases, maxItems: 140);
        var categoryHints = categories != null && categories.Count > 0
            ? string.Join("، ", categories.Select(c => c.Name))
            : "مشروبات، مأكولات، حلويات، خامات ومستلزمات";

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
            "- `suggestedSupplierName`: اسم المورد أو الجهة المصدّرة للفاتورة إن ظهر، وإلا null.\n" +
            $"- `suggestedCategoryName`: اقترح أنسب تصنيف لكل صنف من التصنيفات: {categoryHints}.\n" +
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
                        suggestedSupplierName = new { type = "STRING", nullable = true },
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
                                    isLikelyConsumable = new { type = "BOOLEAN" },
                                    suggestedCategoryName = new { type = "STRING", nullable = true }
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
        var primaryModel = UpgradeRetiredOrDefaultModel(model);
        var effectiveModel = primaryModel;
        bool switchedFromRetired = false;
        var requestJson = JsonSerializer.Serialize(requestBody);

        var (ok, rawJson, statusCode, errorMsg) = await SendGenerateContentAsync(primaryModel, cleanKey, requestJson, cancellationToken);
        if (!ok && statusCode is System.Net.HttpStatusCode.ServiceUnavailable or System.Net.HttpStatusCode.TooManyRequests)
        {
            await Task.Delay(1200, cancellationToken);
            (ok, rawJson, statusCode, errorMsg) = await SendGenerateContentAsync(primaryModel, cleanKey, requestJson, cancellationToken);
        }
        if (!ok && ShouldFallbackOnStatus(statusCode))
        {
            var initialStatus = statusCode;
            var listResult = await ListAvailableModelsAsync(cleanKey, cancellationToken);
            var fallbackPool = (listResult.Ok && listResult.Models.Count > 0 ? listResult.Models : RecommendedModels)
                .Concat(RecommendedModels)
                .Select(NormalizeModelName)
                .Where(m => !IsRetiredModel(m) && !string.Equals(m, primaryModel, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(4)
                .ToList();

            foreach (var fallbackModel in fallbackPool)
            {
                (ok, rawJson, statusCode, errorMsg) = await SendGenerateContentAsync(fallbackModel, cleanKey, requestJson, cancellationToken);
                if (ok)
                {
                    effectiveModel = fallbackModel;
                    switchedFromRetired = initialStatus is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Gone;
                    break;
                }
                if (!ShouldFallbackOnStatus(statusCode))
                    break;
            }
        }

        if (!ok)
        {
            int code = statusCode.HasValue ? (int)statusCode.Value : 0;
            var detail = string.IsNullOrWhiteSpace(errorMsg) ? "تأكد من صلاحية المفتاح والموديل المختار." : errorMsg;
            var prefix = statusCode == System.Net.HttpStatusCode.ServiceUnavailable
                ? $"ضغط مؤقت على خوادم Gemini ({code}) رغم تجربة الموديلات البديلة"
                : $"تعذر تحليل الفاتورة عبر Gemini ({code})";
            throw new HttpRequestException($"{prefix}: {detail}", null, statusCode);
        }

        return new RawScanExecutionResult(ExtractCandidateText(rawJson), effectiveModel, switchedFromRetired);
    }

    private async Task<(bool Ok, string RawBody, System.Net.HttpStatusCode? StatusCode, string? ErrorMessage)> SendGenerateContentAsync(
        string model,
        string cleanKey,
        string requestJson,
        CancellationToken cancellationToken)
    {
        var url = $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(model)}:generateContent";
        using var req = new HttpRequestMessage(HttpMethod.Post, url);
        req.Headers.TryAddWithoutValidation("x-goog-api-key", cleanKey);
        req.Content = new StringContent(requestJson, Encoding.UTF8, "application/json");
        using var resp = await SharedHttpClient.SendAsync(req, cancellationToken);
        var rawJson = await resp.Content.ReadAsStringAsync(cancellationToken);
        if (resp.IsSuccessStatusCode)
            return (true, rawJson, resp.StatusCode, null);

        return (false, rawJson, resp.StatusCode, ExtractApiErrorMessage(rawJson));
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

    public static ScannedInvoiceResult ParseAndMatchResponse(
        string jsonPayload,
        IReadOnlyList<CatalogItem> catalogItems,
        IReadOnlyList<CatalogItemAlias>? aliases = null,
        IReadOnlyList<ItemCategory>? categories = null)
    {
        var clean = StripMarkdownCodeFences(jsonPayload);
        var dto = JsonSerializer.Deserialize<GeminiInvoiceJsonDto>(clean, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            NumberHandling = JsonNumberHandling.AllowReadingFromString
        }) ?? new GeminiInvoiceJsonDto();

        var result = new ScannedInvoiceResult
        {
            StatementNumber = dto.StatementNumber,
            ReceiptNumber = dto.ReceiptNumber,
            SuggestedSupplierName = string.IsNullOrWhiteSpace(dto.SuggestedSupplierName) ? null : dto.SuggestedSupplierName.Trim(),
            PrintedTotal = dto.PrintedTotal,
            HandwrittenGrandTotal = dto.HandwrittenGrandTotal
        };

        if (!string.IsNullOrWhiteSpace(dto.InvoiceDate))
        {
            var normalizedDate = ConvertArabicIndicDigits(dto.InvoiceDate.Trim());
            if (DateTime.TryParse(normalizedDate, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AllowWhiteSpaces, out var parsedDate) &&
                parsedDate.Year >= 2000 && parsedDate.Year <= DateTime.Today.Year + 1)
            {
                result.InvoiceDate = parsedDate.Date;
            }
        }

        foreach (var l in dto.Lines ?? new List<GeminiLineJsonDto>())
        {
            var rawName = (l.ItemName ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(rawName))
                continue;
            var qty = l.Quantity > 0 ? l.Quantity : 1m;
            var rawTotalCost = Math.Max(0m, l.TotalCost);
            var rawUnitCost = Math.Max(0m, l.UnitCostPrice);
            var unitCost = rawUnitCost > 0 ? rawUnitCost : (qty > 0 ? Math.Round(rawTotalCost / qty, 2) : 0m);
            var totalCost = rawTotalCost > 0 ? rawTotalCost : Math.Round(qty * unitCost, 2);

            var (matched, confidence) = FindBestCatalogMatchWithConfidence(rawName, catalogItems, aliases);
            var suggestedCategoryId = matched?.CategoryId ?? ResolveCategoryId(l.SuggestedCategoryName, categories);

            result.Lines.Add(new ScannedInvoiceLine
            {
                RawExtractedName = rawName,
                ItemName = matched?.Name ?? rawName,
                Quantity = qty,
                UnitCostPrice = unitCost,
                TotalCost = totalCost,
                HandwrittenTotalSellValue = l.HandwrittenTotalSellValue,
                DetectedUnitsPerPack = Math.Max(1, l.DetectedUnitsPerPack > 0 ? l.DetectedUnitsPerPack : (matched?.UnitsPerPack ?? 1)),
                IsLikelyConsumable = l.IsLikelyConsumable || (matched?.PricingMode == PricingMode.ConsumableZero && l.HandwrittenTotalSellValue is null or <= 0),
                SuggestedCategoryName = string.IsNullOrWhiteSpace(l.SuggestedCategoryName) ? null : l.SuggestedCategoryName.Trim(),
                SuggestedCategoryId = suggestedCategoryId,
                MatchedCatalogItemId = matched?.Id,
                MatchedCatalogItem = matched,
                Confidence = confidence
            });
        }

        return result;
    }

    private static int? ResolveCategoryId(string? suggestedCategoryName, IReadOnlyList<ItemCategory>? categories)
    {
        if (string.IsNullOrWhiteSpace(suggestedCategoryName) || categories == null || categories.Count == 0)
            return null;

        var normTarget = NormalizeArabic(suggestedCategoryName);
        if (string.IsNullOrEmpty(normTarget))
            return null;

        foreach (var c in categories)
        {
            var normCat = NormalizeArabic(c.Name);
            if (normCat == normTarget || normCat.Contains(normTarget, StringComparison.Ordinal) || normTarget.Contains(normCat, StringComparison.Ordinal))
                return c.Id;
        }
        return null;
    }

    public static CatalogItem? FindBestCatalogMatch(
        string rawName,
        IReadOnlyList<CatalogItem> catalogItems,
        IReadOnlyList<CatalogItemAlias>? aliases = null) =>
        FindBestCatalogMatchWithConfidence(rawName, catalogItems, aliases).Item;

    public static (CatalogItem? Item, MatchConfidence Confidence) FindBestCatalogMatchWithConfidence(
        string rawName,
        IReadOnlyList<CatalogItem> catalogItems,
        IReadOnlyList<CatalogItemAlias>? aliases = null)
    {
        if (string.IsNullOrWhiteSpace(rawName) || catalogItems.Count == 0)
            return (null, MatchConfidence.Unmatched);

        var candidateItems = catalogItems.Where(c => c.IsActive).ToList();
        if (candidateItems.Count == 0)
            return (null, MatchConfidence.Unmatched);

        var normInput = NormalizeArabic(rawName);
        if (string.IsNullOrEmpty(normInput))
            return (null, MatchConfidence.Unmatched);

        // 1. Exact normalized match
        foreach (var item in candidateItems)
        {
            var normItem = string.IsNullOrWhiteSpace(item.NormalizedName) ? NormalizeArabic(item.Name) : item.NormalizedName;
            if (normItem == normInput)
                return (item, MatchConfidence.High);
        }

        // 2. Self-learned alias exact match
        if (aliases != null && aliases.Count > 0)
        {
            var byId = candidateItems.ToDictionary(c => c.Id);
            foreach (var alias in aliases)
            {
                var normAlias = string.IsNullOrWhiteSpace(alias.NormalizedAlias)
                    ? NormalizeArabic(alias.AliasName)
                    : alias.NormalizedAlias;
                if (normAlias == normInput && byId.TryGetValue(alias.CatalogItemId, out var aliasTarget))
                    return (aliasTarget, MatchConfidence.High);
            }
        }

        // 3. Containment or token overlap score
        var inputTokens = normInput.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        CatalogItem? best = null;
        double bestScore = 0;

        foreach (var item in candidateItems)
        {
            var normItem = string.IsNullOrWhiteSpace(item.NormalizedName) ? NormalizeArabic(item.Name) : item.NormalizedName;
            if (string.IsNullOrEmpty(normItem)) continue;

            if (normItem.Contains(normInput, StringComparison.Ordinal) || normInput.Contains(normItem, StringComparison.Ordinal))
            {
                double lenRatio = (double)Math.Min(normItem.Length, normInput.Length) / Math.Max(normItem.Length, normInput.Length);
                double containScore = 0.60 + (0.17 * lenRatio);
                if (containScore > bestScore)
                {
                    bestScore = containScore;
                    best = item;
                }
                continue;
            }

            var itemTokens = normItem.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (itemTokens.Length == 0 || inputTokens.Length == 0) continue;

            int overlap = inputTokens.Count(t => itemTokens.Any(it => it == t || (t.Length >= 3 && it.Length >= 3 && (it.Contains(t, StringComparison.Ordinal) || t.Contains(it, StringComparison.Ordinal)))));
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

    private static string ConvertArabicIndicDigits(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        var chars = text.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            if (chars[i] is >= '\u0660' and <= '\u0669')
                chars[i] = (char)('0' + (chars[i] - '\u0660'));
            else if (chars[i] is >= '\u06F0' and <= '\u06F9')
                chars[i] = (char)('0' + (chars[i] - '\u06F0'));
        }
        return new string(chars);
    }

    public static string NormalizeArabic(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text.Trim())
        {
            // Remove Arabic diacritics
            if (ch is >= '\u064B' and <= '\u065F' or '\u0670') continue;

            // Normalize Arabic-Indic digits (٠-٩, ۰-۹) to Western ASCII digits (0-9)
            if (ch is >= '\u0660' and <= '\u0669')
            {
                sb.Append((char)('0' + (ch - '\u0660')));
                continue;
            }
            if (ch is >= '\u06F0' and <= '\u06F9')
            {
                sb.Append((char)('0' + (ch - '\u06F0')));
                continue;
            }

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
            if (firstNewline >= 0)
            {
                t = t[(firstNewline + 1)..];
            }
            else
            {
                t = t[3..];
                if (t.StartsWith("json", StringComparison.OrdinalIgnoreCase))
                    t = t[4..];
            }
            if (t.EndsWith("```")) t = t[..^3];
        }
        return t.Trim();
    }

    private class GeminiInvoiceJsonDto
    {
        public string? StatementNumber { get; set; }
        public string? ReceiptNumber { get; set; }
        public string? InvoiceDate { get; set; }
        public string? SuggestedSupplierName { get; set; }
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
        public string? SuggestedCategoryName { get; set; }
    }
}
