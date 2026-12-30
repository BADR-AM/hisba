using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using BuffetManager.Core.OfflineAi;
using BuffetManager.Core.Services;
using SkiaSharp;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace BuffetManager.App.Services;

/// <summary>
/// قراءة الفواتير المطبوعة أوفلاين باستخدام محرك Windows.Media.Ocr المدمج في ويندوز 10/11 (دون اتصال أو Ollama).
/// </summary>
public sealed class WindowsMediaOcrProvider : IPlatformTextOcrProvider
{
    public bool IsSupported
    {
        get
        {
            try { return CreateBestEngine() != null; }
            catch { return false; }
        }
    }

    private static OcrEngine? CreateBestEngine()
    {
        foreach (var tag in new[] { "ar-EG", "ar", "ar-SA" })
        {
            try
            {
                var lang = new Language(tag);
                if (OcrEngine.IsLanguageSupported(lang))
                {
                    var engine = OcrEngine.TryCreateFromLanguage(lang);
                    if (engine != null) return engine;
                }
            }
            catch { }
        }

        try { return OcrEngine.TryCreateFromUserProfileLanguages(); }
        catch { return null; }
    }

    public async Task<string?> ExtractTextFromImageAsync(string imagePath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
            return null;

        var ext = Path.GetExtension(imagePath).ToLowerInvariant();
        if (ext == ".pdf")
            return null;

        var engine = CreateBestEngine();
        if (engine == null)
            return null;

        var rawBytes = await File.ReadAllBytesAsync(imagePath, ct);
        if (rawBytes.Length == 0)
            return null;

        var rawMime = ext switch
        {
            ".png" => "image/png",
            ".webp" => "image/webp",
            ".bmp" => "image/bmp",
            _ => "image/jpeg"
        };

        var (normalizedB64, _, _) = GeminiInvoiceScannerService.PrepareImageForAi(rawBytes, rawMime);
        var normalizedBytes = Convert.FromBase64String(normalizedB64);

        using var decoded = SKBitmap.Decode(normalizedBytes);
        if (decoded == null || decoded.Width <= 0 || decoded.Height <= 0)
            return null;

        // Ensure Bgra8888 Premul for Windows.Media.Ocr SoftwareBitmap
        SKBitmap? converted = null;
        var src = decoded;
        if (decoded.ColorType != SKColorType.Bgra8888 || decoded.AlphaType != SKAlphaType.Premul)
        {
            converted = new SKBitmap(new SKImageInfo(decoded.Width, decoded.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
            if (!decoded.CopyTo(converted, SKColorType.Bgra8888))
            {
                converted.Dispose();
                return null;
            }
            src = converted;
        }

        try
        {
            var pixelBytes = src.GetPixelSpan().ToArray();
            using var softBitmap = SoftwareBitmap.CreateCopyFromBuffer(
                pixelBytes.AsBuffer(),
                BitmapPixelFormat.Bgra8,
                src.Width,
                src.Height,
                BitmapAlphaMode.Premultiplied);

            ct.ThrowIfCancellationRequested();
            var result = await engine.RecognizeAsync(softBitmap);
            if (result?.Lines == null || result.Lines.Count == 0)
                return result?.Text;

            return string.Join(Environment.NewLine, result.Lines.Select(l => l.Text));
        }
        finally
        {
            converted?.Dispose();
        }
    }
}
