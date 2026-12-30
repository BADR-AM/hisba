using System.Text.Json;
using ESCPOS_NET;
using ESCPOS_NET.Emitters;
using ESCPOS_NET.Utilities;
using QuestPDF.Drawing;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace BuffetManager.Core.Services;

public enum ThermalPrinterConnectionType
{
    PreviewOnly = 0,
    NetworkTcp = 1,
    SerialCom = 2,
    SharedOrUsbPath = 3
}

public sealed class ThermalPrinterConfig
{
    public ThermalPrinterConnectionType ConnectionType { get; set; } = ThermalPrinterConnectionType.PreviewOnly;
    public int PaperWidthMm { get; set; } = 80;
    public string NetworkHost { get; set; } = "192.168.1.200";
    public int NetworkPort { get; set; } = 9100;
    public string SerialPortName { get; set; } = "COM3";
    public int SerialBaudRate { get; set; } = 9600;
    public string SharedOrDevicePath { get; set; } = @"\\localhost\POS80";
}

public sealed record ThermalReceiptRow(string Label, string Value, bool IsHighlight = false);

public sealed record ThermalReceiptData(
    string Title,
    string BuffetName,
    string Subtitle,
    IReadOnlyList<ThermalReceiptRow> Rows,
    string? FooterNote = null,
    string? BarcodeValue = null);

public sealed record ThermalPrintResult(
    bool SentToPrinter,
    string? PreviewPngPath,
    byte[] PreviewPngBytes,
    string Message);

/// <summary>
/// خدمة الطباعة الحرارية المباشرة (ESC/POS) عبر تحويل الإيصالات العربية من QuestPDF إلى صورة نقطية عالية الدقة.
/// </summary>
public static class ThermalPrintService
{
    private const string PdfArabicFont = "Readex Pro";
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    static ThermalPrintService()
    {
        QuestPDF.Settings.License = LicenseType.Community;
        QuestPDF.Settings.UseSystemFonts = true;

        var asm = typeof(ThermalPrintService).Assembly;
        foreach (var resName in asm.GetManifestResourceNames())
        {
            if (resName.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase))
            {
                using var stream = asm.GetManifestResourceStream(resName);
                if (stream != null)
                    FontManager.RegisterFontFromStream(stream);
            }
        }
    }

    public static string GetConfigFilePath()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "BuffetManager");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "printer-settings.json");
    }

    public static ThermalPrinterConfig LoadConfig()
    {
        try
        {
            var path = GetConfigFilePath();
            if (!File.Exists(path))
                return new ThermalPrinterConfig();

            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<ThermalPrinterConfig>(json) ?? new ThermalPrinterConfig();
        }
        catch
        {
            return new ThermalPrinterConfig();
        }
    }

    public static void SaveConfig(ThermalPrinterConfig config)
    {
        var normalized = new ThermalPrinterConfig
        {
            ConnectionType = config.ConnectionType,
            PaperWidthMm = config.PaperWidthMm == 58 ? 58 : 80,
            NetworkHost = string.IsNullOrWhiteSpace(config.NetworkHost) ? "192.168.1.200" : config.NetworkHost.Trim(),
            NetworkPort = config.NetworkPort is > 0 and <= 65535 ? config.NetworkPort : 9100,
            SerialPortName = string.IsNullOrWhiteSpace(config.SerialPortName) ? "COM3" : config.SerialPortName.Trim(),
            SerialBaudRate = config.SerialBaudRate > 0 ? config.SerialBaudRate : 9600,
            SharedOrDevicePath = config.SharedOrDevicePath?.Trim() ?? string.Empty
        };

        File.WriteAllText(GetConfigFilePath(), JsonSerializer.Serialize(normalized, JsonOptions));
    }

    public static int GetPixelWidth(int paperWidthMm) => paperWidthMm == 58 ? 384 : 576;

    /// <summary>
    /// تصيير الإيصال العربي كصورة PNG أحادية/واضحة بعرض 58 مم (384 px) أو 80 مم (576 px).
    /// </summary>
    public static byte[] RenderReceiptPngBytes(ThermalReceiptData receipt, int paperWidthMm = 80)
    {
        bool narrow = paperWidthMm == 58;
        float pageWidthPts = narrow ? 192f : 288f; // 144 DPI -> 384px / 576px exact match

        var doc = Document.Create(container =>
        {
            container.Page(page =>
            {
                page.ContinuousSize(pageWidthPts, Unit.Point);
                page.Margin(8);
                page.PageColor(Colors.White);
                page.ContentFromRightToLeft();
                page.DefaultTextStyle(t => t.FontFamily(PdfArabicFont).FontSize(narrow ? 9.5f : 11f).FontColor("#000000"));

                page.Content().Column(col =>
                {
                    col.Spacing(4);
                    col.Item().AlignCenter().Text(receipt.BuffetName).Bold().FontSize(narrow ? 11.5f : 13.5f);
                    col.Item().AlignCenter().Text(receipt.Title).Bold().FontSize(narrow ? 10.5f : 12f);
                    if (!string.IsNullOrWhiteSpace(receipt.Subtitle))
                        col.Item().AlignCenter().Text(receipt.Subtitle).FontSize(narrow ? 8.5f : 9.5f);

                    col.Item().PaddingVertical(3).LineHorizontal(1).LineColor("#000000");

                    foreach (var row in receipt.Rows)
                    {
                        col.Item().Row(r =>
                        {
                            r.RelativeItem(1.25f).Text(txt =>
                            {
                                var span = txt.Span(row.Label);
                                if (row.IsHighlight) span.Bold();
                            });
                            r.RelativeItem(1f).AlignLeft().Text(txt =>
                            {
                                var span = txt.Span(row.Value);
                                if (row.IsHighlight) span.Bold();
                            });
                        });
                    }

                    if (!string.IsNullOrWhiteSpace(receipt.BarcodeValue))
                    {
                        var bc = BarcodeService.NormalizeBarcode(receipt.BarcodeValue);
                        if (!string.IsNullOrEmpty(bc))
                        {
                            var png = BarcodeService.RenderBarcodePngBytes(bc, narrow ? 260 : 340, 64, 4);
                            col.Item().PaddingTop(4).AlignCenter().Height(36).Image(png).FitArea();
                            col.Item().AlignCenter().Text(bc).FontSize(8.5f);
                        }
                    }

                    col.Item().PaddingVertical(3).LineHorizontal(1).LineColor("#000000");

                    if (!string.IsNullOrWhiteSpace(receipt.FooterNote))
                        col.Item().AlignCenter().Text(receipt.FooterNote).FontSize(narrow ? 8f : 9f);

                    col.Item().AlignCenter().Text($"حِسبة • {DateTime.Now:yyyy-MM-dd HH:mm}").FontSize(8f);
                });
            });
        });

        var images = doc.GenerateImages(new ImageGenerationSettings
        {
            ImageFormat = ImageFormat.Png,
            RasterDpi = 144,
            UseTransparentBackground = false
        }).ToList();

        return images.FirstOrDefault()
            ?? throw new InvalidOperationException("تعذر توليد صورة الإيصال الحراري.");
    }

    /// <summary>
    /// تغليف صورة الإيصال في أوامر ESC/POS القياسية (Initialize + PrintImage + Cut).
    /// </summary>
    public static byte[] BuildEscPosPayload(byte[] receiptPngBytes, int paperWidthMm = 80)
    {
        if (receiptPngBytes is null || receiptPngBytes.Length == 0)
            throw new ArgumentException("صورة الإيصال فارغة.", nameof(receiptPngBytes));

        int maxWidth = GetPixelWidth(paperWidthMm);
        var e = new EPSON();
        return ByteSplicer.Combine(
            e.Initialize(),
            e.CenterAlign(),
            e.PrintImage(receiptPngBytes, isHiDPI: true, isLegacy: false, maxWidth: maxWidth, color: 0),
            e.FullCutAfterFeed(3));
    }

    public static async Task<ThermalPrintResult> PrintReceiptAsync(
        ThermalReceiptData receipt,
        ThermalPrinterConfig? configOverride = null,
        CancellationToken ct = default)
    {
        var cfg = configOverride ?? LoadConfig();
        var pngBytes = RenderReceiptPngBytes(receipt, cfg.PaperWidthMm);
        var previewPath = SavePreviewPng(pngBytes);

        if (cfg.ConnectionType == ThermalPrinterConnectionType.PreviewOnly)
        {
            return new ThermalPrintResult(
                SentToPrinter: false,
                PreviewPngPath: previewPath,
                PreviewPngBytes: pngBytes,
                Message: "تم تجهيز معاينة الإيصال الحراري بنجاح (وضع المعاينة).");
        }

        var payload = BuildEscPosPayload(pngBytes, cfg.PaperWidthMm);

        switch (cfg.ConnectionType)
        {
            case ThermalPrinterConnectionType.NetworkTcp:
                if (string.IsNullOrWhiteSpace(cfg.NetworkHost))
                    throw new InvalidOperationException("يرجى إدخال عنوان IP الخاص بالطابعة الشبكية.");

                var netSettings = new ImmediateNetworkPrinterSettings
                {
                    ConnectionString = $"{cfg.NetworkHost.Trim()}:{cfg.NetworkPort}",
                    PrinterName = "HisbaThermal",
                    ConnectTimeoutMs = 4000,
                    SendTimeoutMs = 6000
                };
                var netPrinter = new ImmediateNetworkPrinter(netSettings);
                ct.ThrowIfCancellationRequested();
                await netPrinter.WriteAsync(payload).WaitAsync(ct);
                return new ThermalPrintResult(true, previewPath, pngBytes,
                    $"تم إرسال الإيصال إلى الطابعة الشبكية ({cfg.NetworkHost}:{cfg.NetworkPort}).");

            case ThermalPrinterConnectionType.SerialCom:
                if (string.IsNullOrWhiteSpace(cfg.SerialPortName))
                    throw new InvalidOperationException("يرجى تحديد منفذ COM للطابعة التسلسلية.");

                var serialPortName = cfg.SerialPortName.Trim();
                var serialBaud = cfg.SerialBaudRate;
                await Task.Run(() =>
                {
                    ct.ThrowIfCancellationRequested();
                    using var serialPrinter = new SerialPrinter(serialPortName, serialBaud);
                    serialPrinter.Write(payload);
                }, ct);
                return new ThermalPrintResult(true, previewPath, pngBytes,
                    $"تمت الطباعة عبر المنفذ التسلسلي ({cfg.SerialPortName}).");

            case ThermalPrinterConnectionType.SharedOrUsbPath:
                if (string.IsNullOrWhiteSpace(cfg.SharedOrDevicePath))
                    throw new InvalidOperationException("يرجى تحديد مسار مشاركة الطابعة على ويندوز (مثل \\\\localhost\\POS80).");

                var sharedPath = cfg.SharedOrDevicePath.Trim();
                await Task.Run(() =>
                {
                    ct.ThrowIfCancellationRequested();
                    using var sambaPrinter = new SambaPrinter(Path.GetTempPath(), sharedPath);
                    sambaPrinter.Write(payload);
                }, ct);
                return new ThermalPrintResult(true, previewPath, pngBytes,
                    $"تم إرسال الإيصال إلى الطابعة ({cfg.SharedOrDevicePath}).");

            default:
                return new ThermalPrintResult(false, previewPath, pngBytes, "تم حفظ معاينة الإيصال.");
        }
    }

    private static string SavePreviewPng(byte[] pngBytes)
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "BuffetManager",
            "ThermalPreviews");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"receipt_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png");
        File.WriteAllBytes(path, pngBytes);

        try
        {
            foreach (var stale in new DirectoryInfo(dir).GetFiles("receipt_*.png")
                .OrderByDescending(f => f.CreationTimeUtc)
                .Skip(40))
            {
                stale.Delete();
            }
        }
        catch { }

        return path;
    }
}
