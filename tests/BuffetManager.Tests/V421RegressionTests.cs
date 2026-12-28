using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using BuffetManager.Core.Data;
using BuffetManager.Core.Services;
using SkiaSharp;

namespace BuffetManager.Tests;

public class V421RegressionTests
{
    private static byte[] CreateMinimalPng(int width, int height)
    {
        // Minimal valid 8-bit grayscale PNG (small compressed IDAT; only needs valid IHDR for SKCodec header inspection)
        using var ms = new MemoryStream();
        ms.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });

        void WriteChunk(string type, byte[] data)
        {
            Span<byte> lenBuf = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(lenBuf, data.Length);
            ms.Write(lenBuf);
            var typeBytes = Encoding.ASCII.GetBytes(type);
            ms.Write(typeBytes);
            ms.Write(data);

            var crcInput = new byte[4 + data.Length];
            Buffer.BlockCopy(typeBytes, 0, crcInput, 0, 4);
            Buffer.BlockCopy(data, 0, crcInput, 4, data.Length);
            Span<byte> crcBuf = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(crcBuf, ComputeCrc32(crcInput));
            ms.Write(crcBuf);
        }

        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(0, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4, 4), height);
        ihdr[8] = 8; // bit depth
        ihdr[9] = 0; // grayscale
        WriteChunk("IHDR", ihdr);
        WriteChunk("IEND", Array.Empty<byte>());
        return ms.ToArray();
    }

    private static uint ComputeCrc32(byte[] data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        return ~crc;
    }

    [Fact]
    public void BarcodeService_DecodeBarcodeFromImageBytes_HandlesCorruptOversizedAnd50MpHeader()
    {
        Assert.Null(BarcodeService.DecodeBarcodeFromImageBytes(Encoding.UTF8.GetBytes("not an image")));

        // 100 MP PNG header must be rejected by SKCodec pixel cap without full allocation
        var hundredMpPng = CreateMinimalPng(10000, 10000);
        Assert.Null(BarcodeService.DecodeBarcodeFromImageBytes(hundredMpPng));

        // Positive round-trip on oversized (>1800px) and Gray8 real barcode image
        var barcodePng = BarcodeService.RenderBarcodePngBytes("HSB000042", width: 2000, height: 420);
        Assert.Equal("HSB000042", BarcodeService.DecodeBarcodeFromImageBytes(barcodePng));

        using var orig = SKBitmap.Decode(barcodePng);
        using var gray = orig.Copy(SKColorType.Gray8);
        using var grayImg = SKImage.FromBitmap(gray);
        using var grayEncoded = grayImg.Encode(SKEncodedImageFormat.Png, 100);
        Assert.Equal("HSB000042", BarcodeService.DecodeBarcodeFromImageBytes(grayEncoded.ToArray()));
    }

    [Fact]
    public void GeminiInvoiceScanner_PrepareImageForAi_HandlesInvalidGray8AndBmpTranscode()
    {
        Assert.Throws<InvalidOperationException>(() =>
            GeminiInvoiceScannerService.PrepareImageForAi(Encoding.UTF8.GetBytes("broken-jpeg-payload"), "image/jpeg"));

        // Gray8 image converts cleanly to JPEG
        using var gray = new SKBitmap(new SKImageInfo(1800, 900, SKColorType.Gray8, SKAlphaType.Opaque));
        using var img = SKImage.FromBitmap(gray);
        using var encoded = img.Encode(SKEncodedImageFormat.Png, 90);
        var (outB64, outMime, outTransformed) = GeminiInvoiceScannerService.PrepareImageForAi(encoded.ToArray(), "image/png");
        Assert.True(outTransformed);
        Assert.Equal("image/jpeg", outMime);
        Assert.NotEmpty(outB64);

        // Small BMP must always transcode to JPEG for Gemini compatibility
        // Minimal 2x2 24-bit BMP (66 bytes)
        var bmp = new byte[70];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(2, 4), bmp.Length);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(10, 4), 54);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(14, 4), 40);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(18, 4), 2);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(22, 4), 2);
        BinaryPrimitives.WriteInt16LittleEndian(bmp.AsSpan(26, 2), 1);
        BinaryPrimitives.WriteInt16LittleEndian(bmp.AsSpan(28, 2), 24);
        var (bmpB64, bmpMime, bmpTransformed) = GeminiInvoiceScannerService.PrepareImageForAi(bmp, "image/bmp");
        Assert.True(bmpTransformed);
        Assert.Equal("image/jpeg", bmpMime);
        Assert.NotEmpty(bmpB64);
    }

    [Fact]
    public async Task LocalSyncServer_EnforcesPreAuthBodyLimits_HtmlRateLimit_AndDecodeMagicBytes()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"HisbaV421Sync_{Guid.NewGuid():N}.db");
        try
        {
            var opts = SqliteTestCleanup.CreateFileOptions(dbFile);
            var factory = new TestDbContextFactory(opts);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await DatabaseInitializer.EnsureInitializedAsync(db);
            }

            using var server = new LocalSyncServerService(factory);
            server.Start(0);
            var baseUrl = $"http://127.0.0.1:{server.BoundPort}";
            using var http = new HttpClient();

            // 1. Oversized (>64KB) POST /api/sync/audit-draft with query token only (no X-Hisba-Token header) -> immediate 401 before body read
            static async Task<string> SendPreAuthLargeHeaderAsync(int port, string pathAndQuery, int contentLength)
            {
                using var tcp = new TcpClient();
                await tcp.ConnectAsync(IPAddress.Loopback, port);
                await using var ns = tcp.GetStream();
                var reqText = $"POST {pathAndQuery} HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nContent-Type: application/json\r\nContent-Length: {contentLength}\r\nConnection: close\r\n\r\n";
                var reqBytes = Encoding.ASCII.GetBytes(reqText);
                await ns.WriteAsync(reqBytes);
                await ns.FlushAsync();

                using var reader = new StreamReader(ns, Encoding.UTF8);
                return await reader.ReadLineAsync() ?? string.Empty;
            }

            var queryTokenStatus = await SendPreAuthLargeHeaderAsync(
                server.BoundPort,
                $"/api/sync/audit-draft?token={Uri.EscapeDataString(server.SessionToken)}",
                75 * 1024);
            Assert.Contains("401", queryTokenStatus);

            // 2. Oversized (>64KB) POST /hisba-sync (non-/api/) -> immediate 401 (blocked by pre-auth gate)
            var nonApiStatus = await SendPreAuthLargeHeaderAsync(
                server.BoundPort,
                "/hisba-sync",
                75 * 1024);
            Assert.Contains("401", nonApiStatus);

            // 3. POST /api/barcode/decode-image with invalid magic bytes -> 400 BadRequest
            using var decodeReq = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/barcode/decode-image");
            decodeReq.Headers.Add("X-Hisba-Token", server.SessionToken);
            decodeReq.Content = new StringContent(
                $"{{\"imageBase64\":\"{Convert.ToBase64String(Encoding.UTF8.GetBytes("not-a-real-image"))}\"}}",
                Encoding.UTF8,
                "application/json");
            var decodeResp = await http.SendAsync(decodeReq);
            Assert.Equal(HttpStatusCode.BadRequest, decodeResp.StatusCode);

            // 4. Repeated unauthorized GET /hisba-sync triggers 429 rate limiting
            HttpStatusCode lastStatus = HttpStatusCode.OK;
            for (int i = 0; i < 16; i++)
            {
                var r = await http.GetAsync($"{baseUrl}/hisba-sync");
                lastStatus = r.StatusCode;
                if (lastStatus == HttpStatusCode.TooManyRequests)
                    break;
            }
            Assert.Equal(HttpStatusCode.TooManyRequests, lastStatus);
        }
        finally
        {
            SqliteTestCleanup.DeleteSqliteDatabase(dbFile);
        }
    }
}
