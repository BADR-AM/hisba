using System.Net;
using System.Text;
using System.Text.Json;
using BuffetManager.Core.Data;
using BuffetManager.Core.Models;
using BuffetManager.Core.Services;
using Microsoft.EntityFrameworkCore;
using SkiaSharp;
using Xunit;

namespace BuffetManager.Tests;

public class V330Tests
{
    [Theory]
    [InlineData("6221024001235")]
    [InlineData("HSB000042")]
    public void BarcodeService_RenderAndDecode_RoundTrips(string code)
    {
        var png = BarcodeService.RenderBarcodePngBytes(code, 380, 120, 8);
        Assert.True(png.Length > 200);

        var decoded = BarcodeService.DecodeBarcodeFromImageBytes(png);
        Assert.Equal(code, decoded);
    }

    [Fact]
    public void BarcodeService_NormalizesArabicAndPersianDigits()
    {
        Assert.Equal("6221024001235", BarcodeService.NormalizeBarcode(" ٦٢٢١٠٢٤٠٠١٢٣٥ \r\n"));
        Assert.Equal("123456", BarcodeService.NormalizeBarcode("۱۲۳۴۵۶"));
        Assert.Null(BarcodeService.NormalizeBarcode("   \t  "));
    }

    [Fact]
    public async Task CatalogItem_Barcode_AllowsMultipleNulls_ButRejectsDuplicates()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"hisba_bc_idx_{Guid.NewGuid():N}.db");
        try
        {
            var opts = SqliteTestCleanup.CreateFileOptions(dbFile);
            await using var db = new BuffetDbContext(opts);
            await DatabaseInitializer.EnsureInitializedAsync(db);

            var item1 = new CatalogItem { Name = "صنف 1 بدون باركود", Barcode = null, IsActive = true };
            var item2 = new CatalogItem { Name = "صنف 2 بدون باركود", Barcode = null, IsActive = true };
            db.CatalogItems.AddRange(item1, item2);
            await db.SaveChangesAsync();

            var ledger = new CoreLedgerService(db);
            await ledger.BindCatalogBarcodeAsync(item1.Id, "6221024001235");

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ledger.BindCatalogBarcodeAsync(item2.Id, "6221024001235"));

            var found = await ledger.FindCatalogItemByBarcodeAsync("٦٢٢١٠٢٤٠٠١٢٣٥");
            Assert.NotNull(found);
            Assert.Equal(item1.Id, found!.Id);
        }
        finally
        {
            SqliteTestCleanup.DeleteSqliteDatabase(dbFile);
        }
    }

    [Fact]
    public async Task ExportBarcodeLabelsPdf_GeneratesValidPdfDocument()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"hisba_bc_pdf_{Guid.NewGuid():N}.db");
        var pdfPath = Path.Combine(Path.GetTempPath(), $"hisba_barcodes_{Guid.NewGuid():N}.pdf");
        try
        {
            var opts = SqliteTestCleanup.CreateFileOptions(dbFile);
            await using var db = new BuffetDbContext(opts);
            await DatabaseInitializer.EnsureInitializedAsync(db);

            var items = await db.CatalogItems.AsNoTracking().Take(4).ToListAsync();
            Assert.NotEmpty(items);

            ReportExportService.ExportBarcodeLabelsPdf(items, "بوفيه الاختبار", pdfPath);

            Assert.True(File.Exists(pdfPath));
            var header = await File.ReadAllBytesAsync(pdfPath);
            Assert.True(header.Length > 1000);
            Assert.Equal("%PDF-", Encoding.ASCII.GetString(header, 0, 5));
        }
        finally
        {
            if (File.Exists(pdfPath)) File.Delete(pdfPath);
            SqliteTestCleanup.DeleteSqliteDatabase(dbFile);
        }
    }

    [Fact]
    public async Task LocalSyncServer_BarcodeAndOfflineJsEndpoints_WorkEndToEnd()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"hisba_bc_srv_{Guid.NewGuid():N}.db");
        try
        {
            var opts = SqliteTestCleanup.CreateFileOptions(dbFile);
            var factory = new TestDbContextFactory(opts);
            List<CatalogItem> seeded;
            await using (var db = await factory.CreateDbContextAsync())
            {
                await DatabaseInitializer.EnsureInitializedAsync(db);
                seeded = await db.CatalogItems.OrderBy(c => c.Id).Take(2).ToListAsync();
                Assert.True(seeded.Count >= 2);
            }

            using var server = new LocalSyncServerService(factory);
            server.Start(0);
            using var http = new HttpClient();
            var baseUrl = $"http://127.0.0.1:{server.BoundPort}";

            // Offline html5-qrcode script is embedded and served without external CDN
            var qrJs = await http.GetStringAsync($"{baseUrl}/hisba-sync/html5-qrcode.min.js");
            Assert.True(qrJs.Length > 50_000);
            Assert.Contains("Html5Qrcode", qrJs);

            // Unauthenticated barcode lookup returns 401
            Assert.Equal(HttpStatusCode.Unauthorized,
                (await http.GetAsync($"{baseUrl}/api/catalog/by-barcode/6220001112223")).StatusCode);

            // Bind barcode to item 1
            using var bindReq = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/catalog/bind-barcode");
            bindReq.Headers.Add("X-Hisba-Token", server.SessionToken);
            bindReq.Content = new StringContent(
                JsonSerializer.Serialize(new { catalogItemId = seeded[0].Id, barcode = "6220001112223" }),
                Encoding.UTF8,
                "application/json");
            var bindResp = await http.SendAsync(bindReq);
            Assert.Equal(HttpStatusCode.OK, bindResp.StatusCode);

            // Duplicate bind on item 2 returns 409 Conflict
            using var conflictReq = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/catalog/bind-barcode");
            conflictReq.Headers.Add("X-Hisba-Token", server.SessionToken);
            conflictReq.Content = new StringContent(
                JsonSerializer.Serialize(new { catalogItemId = seeded[1].Id, barcode = "6220001112223" }),
                Encoding.UTF8,
                "application/json");
            Assert.Equal(HttpStatusCode.Conflict, (await http.SendAsync(conflictReq)).StatusCode);

            // Lookup by barcode finds item 1
            using var lookupReq = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/catalog/by-barcode/6220001112223");
            lookupReq.Headers.Add("X-Hisba-Token", server.SessionToken);
            var lookupResp = await http.SendAsync(lookupReq);
            Assert.Equal(HttpStatusCode.OK, lookupResp.StatusCode);
            var lookupBody = await lookupResp.Content.ReadAsStringAsync();
            Assert.Contains(seeded[0].Name, lookupBody);

            // Decode image fallback finds barcode & item from PNG
            var bcPng = BarcodeService.RenderBarcodePngBytes("6220001112223", 380, 120, 10);
            using var decodeReq = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/barcode/decode-image");
            decodeReq.Headers.Add("X-Hisba-Token", server.SessionToken);
            decodeReq.Content = new StringContent(
                JsonSerializer.Serialize(new { imageBase64 = "data:image/png;base64," + Convert.ToBase64String(bcPng) }),
                Encoding.UTF8,
                "application/json");
            var decodeResp = await http.SendAsync(decodeReq);
            Assert.Equal(HttpStatusCode.OK, decodeResp.StatusCode);
            var decodeBody = await decodeResp.Content.ReadAsStringAsync();
            Assert.Contains("\"found\":true", decodeBody);
            Assert.Contains("6220001112223", decodeBody);
        }
        finally
        {
            SqliteTestCleanup.DeleteSqliteDatabase(dbFile);
        }
    }

    [Theory]
    [InlineData(58, 384)]
    [InlineData(80, 576)]
    public async Task ThermalPrintService_RendersExactWidthPng_AndBuildsEscPosPayload(int paperMm, int expectedWidth)
    {
        var receipt = new ThermalReceiptData(
            Title: "إيصال التقفيل اليومي",
            BuffetName: "حِسبة — بوفيه الاختبار",
            Subtitle: "2026-12-16",
            Rows:
            [
                new("مبيعات اليوم:", "1,250.00 ج.م", IsHighlight: true),
                new("صافي الكاش:", "980.00 ج.م", IsHighlight: true)
            ],
            FooterNote: "شكراً لاستخدام حِسبة",
            BarcodeValue: "HSB000010");

        var png = ThermalPrintService.RenderReceiptPngBytes(receipt, paperMm);
        using (var bmp = SKBitmap.Decode(png))
        {
            Assert.NotNull(bmp);
            Assert.Equal(expectedWidth, bmp!.Width);
            Assert.True(bmp.Height > 100);
        }

        var escPos = ThermalPrintService.BuildEscPosPayload(png, paperMm);
        Assert.True(escPos.Length > 200);
        Assert.Equal(0x1B, escPos[0]); // ESC @ initialize

        var result = await ThermalPrintService.PrintReceiptAsync(
            receipt,
            new ThermalPrinterConfig
            {
                ConnectionType = ThermalPrinterConnectionType.PreviewOnly,
                PaperWidthMm = paperMm
            });
        Assert.False(result.SentToPrinter);
        Assert.NotNull(result.PreviewPngPath);
        Assert.True(File.Exists(result.PreviewPngPath));
        try { File.Delete(result.PreviewPngPath!); } catch { }
    }

    [Fact]
    public void ArabicTimeFormatter_UsesNaturalArabicAndEuropeanDigitsOnly()
    {
        var nowUtc = new DateTime(2026, 12, 16, 18, 0, 0, DateTimeKind.Utc);
        var fiveMinsAgo = nowUtc.AddMinutes(-5);
        var formatted = ArabicTimeFormatter.ToRelativeArabic(fiveMinsAgo, nowUtc);

        Assert.False(string.IsNullOrWhiteSpace(formatted));
        Assert.DoesNotContain(formatted, ch => ch is >= '٠' and <= '٩' or >= '۰' and <= '۹');
        Assert.Contains("5", formatted);
    }
}
