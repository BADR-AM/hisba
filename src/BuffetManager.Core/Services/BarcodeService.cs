using System.Runtime.InteropServices;
using System.Text;
using SkiaSharp;
using ZXing;
using ZXing.Common;
using ZXing.Rendering;

namespace BuffetManager.Core.Services;

/// <summary>
/// خدمة توليد وقراءة وتطبيع أكواد الباركود (EAN-13 / EAN-8 / Code 128) باستخدام ZXing.Net و SkiaSharp.
/// </summary>
public static class BarcodeService
{
    public const int MaxBarcodeLength = 64;

    /// <summary>
    /// تطبيع نص الباركود وتحويل الأرقام العربية/الفارسية إلى 0-9 وإزالة المسافات والمحارف غير المرئية.
    /// </summary>
    public static string? NormalizeBarcode(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw.Trim())
        {
            if (ch is >= '٠' and <= '٩')
            {
                sb.Append((char)('0' + (ch - '٠')));
            }
            else if (ch is >= '۰' and <= '۹')
            {
                sb.Append((char)('0' + (ch - '۰')));
            }
            else if (!char.IsControl(ch) && !char.IsWhiteSpace(ch))
            {
                sb.Append(ch);
            }
        }

        var normalized = sb.ToString();
        if (normalized.Length == 0)
            return null;

        return normalized.Length > MaxBarcodeLength
            ? normalized[..MaxBarcodeLength]
            : normalized;
    }

    public static string GenerateInternalCode(int catalogItemId)
    {
        return $"HSB{Math.Max(0, catalogItemId):D6}";
    }

    /// <summary>
    /// اختيار صيغة الباركود المناسبة تلقائياً مع التراجع إلى Code 128 عند عدم تطابق خانة التحقق في EAN.
    /// </summary>
    public static PixelData RenderBarcodePixelData(string rawCode, int width = 360, int height = 110, int margin = 6)
    {
        var code = NormalizeBarcode(rawCode)
            ?? throw new ArgumentException("الباركود فارغ أو غير صالح.", nameof(rawCode));

        var candidateFormat = DetectBestFormat(code);
        try
        {
            return WritePixelData(code, candidateFormat, width, height, margin);
        }
        catch when (candidateFormat != BarcodeFormat.CODE_128)
        {
            return WritePixelData(code, BarcodeFormat.CODE_128, width, height, margin);
        }
    }

    public static byte[] RenderBarcodePngBytes(string rawCode, int width = 360, int height = 110, int margin = 6)
    {
        var pixelData = RenderBarcodePixelData(rawCode, width, height, margin);

        using var bitmap = new SKBitmap(
            new SKImageInfo(pixelData.Width, pixelData.Height, SKColorType.Bgra8888, SKAlphaType.Premul));

        var pixelsPtr = bitmap.GetPixels();
        if (pixelsPtr == IntPtr.Zero || pixelData.Pixels.Length > bitmap.ByteCount)
            throw new InvalidOperationException("بيانات بكسل الباركود غير صالحة.");
        Marshal.Copy(pixelData.Pixels, 0, pixelsPtr, pixelData.Pixels.Length);

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100)
            ?? throw new InvalidOperationException("تعذر ترميز صورة الباركود.");
        return data.ToArray();
    }

    public static string? DecodeBarcodeFromImageBytes(byte[] imageBytes)
    {
        if (imageBytes is null || imageBytes.Length == 0)
            return null;

        const int maxDecodeDim = 1800;
        const long maxInputPixels = 50_000_000L;
        using (var codecStream = new MemoryStream(imageBytes, writable: false))
        using (var codec = SKCodec.Create(codecStream))
        {
            if (codec == null)
                return null;
            var info = codec.Info;
            if (info.Width <= 0 || info.Height <= 0 || (long)info.Width * info.Height > maxInputPixels)
                return null;
        }

        using var decoded = SKBitmap.Decode(imageBytes);
        if (decoded is null || decoded.Width <= 0 || decoded.Height <= 0)
            return null;

        SKBitmap? resized = null;
        if (decoded.Width > maxDecodeDim || decoded.Height > maxDecodeDim)
        {
            double scale = (double)maxDecodeDim / Math.Max(decoded.Width, decoded.Height);
            int w = Math.Max(1, (int)Math.Round(decoded.Width * scale));
            int h = Math.Max(1, (int)Math.Round(decoded.Height * scale));
            resized = decoded.Resize(
                new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul),
                new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        }

        using var _resizedScope = resized;
        var baseBitmap = resized ?? decoded;

        using var rgba = baseBitmap.ColorType == SKColorType.Bgra8888
            ? null
            : baseBitmap.Copy(SKColorType.Bgra8888);
        var sourceBitmap = rgba ?? baseBitmap;
        if (sourceBitmap.ColorType != SKColorType.Bgra8888)
            return null;

        var srcPtr = sourceBitmap.GetPixels();
        if (srcPtr == IntPtr.Zero)
            return null;
        var byteCount = checked(sourceBitmap.RowBytes * sourceBitmap.Height);
        var pixels = new byte[byteCount];
        Marshal.Copy(srcPtr, pixels, 0, byteCount);

        var luminance = new RGBLuminanceSource(
            pixels,
            sourceBitmap.Width,
            sourceBitmap.Height,
            RGBLuminanceSource.BitmapFormat.BGRA32);

        var reader = new BarcodeReaderGeneric
        {
            AutoRotate = true,
            Options = new DecodingOptions
            {
                TryHarder = true,
                TryInverted = true,
                PossibleFormats =
                [
                    BarcodeFormat.EAN_13,
                    BarcodeFormat.EAN_8,
                    BarcodeFormat.UPC_A,
                    BarcodeFormat.UPC_E,
                    BarcodeFormat.CODE_128,
                    BarcodeFormat.CODE_39,
                    BarcodeFormat.QR_CODE
                ]
            }
        };

        var result = reader.Decode(luminance);
        return NormalizeBarcode(result?.Text);
    }

    private static BarcodeFormat DetectBestFormat(string code)
    {
        if (code.Length == 13 && code.All(char.IsAsciiDigit))
            return BarcodeFormat.EAN_13;
        if (code.Length == 8 && code.All(char.IsAsciiDigit))
            return BarcodeFormat.EAN_8;
        if (code.Length == 12 && code.All(char.IsAsciiDigit))
            return BarcodeFormat.UPC_A;
        return BarcodeFormat.CODE_128;
    }

    private static PixelData WritePixelData(string code, BarcodeFormat format, int width, int height, int margin)
    {
        var writer = new BarcodeWriterPixelData
        {
            Format = format,
            Options = new EncodingOptions
            {
                Width = Math.Max(120, width),
                Height = Math.Max(48, height),
                Margin = Math.Max(0, margin),
                PureBarcode = true
            }
        };
        return writer.Write(code);
    }
}
