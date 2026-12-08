using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BuffetManager.Core.Data;
using BuffetManager.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace BuffetManager.Core.Services;

public class LocalSyncServerService : IDisposable
{
    private readonly IDbContextFactory<BuffetDbContext> _dbFactory;
    private readonly ConcurrentDictionary<Guid, NetworkStream> _wsClients = new();
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private DateTime _lastMobileActivityUtc = DateTime.MinValue;
    private string _sessionToken = GenerateNewToken();

    public LocalSyncServerService(IDbContextFactory<BuffetDbContext> dbFactory)
    {
        _dbFactory = dbFactory;
    }

    public bool IsRunning { get; private set; }
    public int BoundPort { get; private set; } = 8080;
    public string LocalIpAddress { get; private set; } = "127.0.0.1";
    public string SessionToken => _sessionToken;
    public string ServerBaseUrl => $"http://{LocalIpAddress}:{BoundPort}";
    public string SyncPageUrl => $"{ServerBaseUrl}/hisba-sync?token={Uri.EscapeDataString(_sessionToken)}";
    public bool IsMobileConnected => _wsClients.Count > 0 || (DateTime.UtcNow - _lastMobileActivityUtc).TotalSeconds < 25;
    public int ConnectedClientsCount => Math.Max(_wsClients.Count, IsMobileConnected ? 1 : 0);

    public event Action? StatusChanged;
    public event Action<MobileInboxItem>? InboxItemReceived;

    private static string GenerateNewToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
    }

    public void RegenerateSessionToken()
    {
        _sessionToken = GenerateNewToken();
        _lastMobileActivityUtc = DateTime.MinValue;
        foreach (var kv in _wsClients.ToArray())
        {
            if (_wsClients.TryRemove(kv.Key, out var wsStream))
            {
                try { wsStream.Dispose(); } catch { }
            }
        }
        StatusChanged?.Invoke();
    }

    public static string DetectLanIpAddress()
    {
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                if (ni.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase) ||
                    ni.Description.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase) ||
                    ni.Description.Contains("VMware", StringComparison.OrdinalIgnoreCase))
                    continue;

                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ua.Address))
                    {
                        var ip = ua.Address.ToString();
                        if (ip.StartsWith("192.168.") || ip.StartsWith("10.") || ip.StartsWith("172."))
                            return ip;
                    }
                }
            }

            foreach (var addr in Dns.GetHostAddresses(Dns.GetHostName()))
            {
                if (addr.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(addr))
                    return addr.ToString();
            }
        }
        catch
        {
            // Fallback below
        }
        return "127.0.0.1";
    }

    public void Start(int preferredPort = 8080)
    {
        if (IsRunning) return;

        _sessionToken = GenerateNewToken();
        LocalIpAddress = DetectLanIpAddress();
        _cts = new CancellationTokenSource();

        int[] portsToTry = { preferredPort, 8081, 8088, 0 };
        foreach (var port in portsToTry)
        {
            try
            {
                _listener = new TcpListener(IPAddress.Any, port);
                _listener.Start();
                BoundPort = ((IPEndPoint)_listener.LocalEndpoint).Port;
                IsRunning = true;
                break;
            }
            catch
            {
                _listener = null;
            }
        }

        if (!IsRunning || _listener == null) return;

        _ = Task.Run(() => AcceptLoopAsync(_cts.Token));
        StatusChanged?.Invoke();
    }

    public void Stop()
    {
        if (!IsRunning) return;
        IsRunning = false;
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        foreach (var kv in _wsClients)
        {
            try { kv.Value.Dispose(); } catch { }
        }
        _wsClients.Clear();
        StatusChanged?.Invoke();
    }

    public async Task BroadcastStateAsync()
    {
        if (_wsClients.IsEmpty) return;
        var json = await BuildStatusJsonAsync();
        var frame = BuildWsTextFrame(json);
        foreach (var kv in _wsClients.ToArray())
        {
            try
            {
                await kv.Value.WriteAsync(frame);
            }
            catch
            {
                _wsClients.TryRemove(kv.Key, out _);
            }
        }
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener != null)
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync(ct);
                _ = Task.Run(() => HandleClientAsync(client, ct), ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                if (ct.IsCancellationRequested) break;
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            client.ReceiveTimeout = 15000;
            client.SendTimeout = 15000;
            using var stream = client.GetStream();

            var req = await ReadHttpRequestAsync(stream, ct);
            if (req == null) return;

            if (req.Method == "OPTIONS")
            {
                await WriteHttpResponseAsync(stream, 204, "text/plain", Array.Empty<byte>());
                return;
            }

            // WebSocket upgrade on /ws (requires ?token=... or X-Hisba-Token)
            if (req.Path.StartsWith("/ws", StringComparison.OrdinalIgnoreCase) &&
                req.Headers.TryGetValue("sec-websocket-key", out var wsKey))
            {
                if (!IsTokenValid(req, allowQueryToken: true))
                {
                    await WriteUnauthorizedAsync(stream);
                    return;
                }
                await HandleWebSocketClientAsync(stream, wsKey, ct);
                return;
            }

            if (req.Path.Equals("/", StringComparison.OrdinalIgnoreCase) ||
                req.Path.StartsWith("/hisba-sync", StringComparison.OrdinalIgnoreCase))
            {
                if (!IsTokenValid(req, allowQueryToken: true))
                {
                    var unauthHtml = Encoding.UTF8.GetBytes(
                        "<html lang=\"ar\" dir=\"rtl\"><body style=\"background:#0F172A;color:#F87171;font-family:sans-serif;text-align:center;padding:40px\">" +
                        "<h2>401 — غير مصرح بالوصول</h2><p>انتهت صلاحية رمز الجلسة أو الرابط غير صحيح. يُرجى مسح كود QR الجديد من جهاز حِسبة.</p></body></html>");
                    await WriteHttpResponseAsync(stream, 401, "text/html; charset=utf-8", unauthHtml);
                    return;
                }
                MarkMobileActivity();
                var html = Encoding.UTF8.GetBytes(GetMobileWebAppHtml(_sessionToken));
                await WriteHttpResponseAsync(stream, 200, "text/html; charset=utf-8", html);
                return;
            }

            if (req.Path.StartsWith("/api/status", StringComparison.OrdinalIgnoreCase) ||
                req.Path.StartsWith("/api/metrics", StringComparison.OrdinalIgnoreCase))
            {
                if (!IsTokenValid(req, allowQueryToken: false))
                {
                    await WriteUnauthorizedAsync(stream);
                    return;
                }
                MarkMobileActivity();
                var json = await BuildStatusJsonAsync();
                await WriteHttpResponseAsync(stream, 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json));
                return;
            }

            if (req.Path.StartsWith("/api/transactions", StringComparison.OrdinalIgnoreCase))
            {
                if (!IsTokenValid(req, allowQueryToken: false))
                {
                    await WriteUnauthorizedAsync(stream);
                    return;
                }
                MarkMobileActivity();
                var json = await BuildTransactionsJsonAsync();
                await WriteHttpResponseAsync(stream, 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json));
                return;
            }

            if (req.Method == "POST" &&
                (req.Path.StartsWith("/api/mobile-inbox", StringComparison.OrdinalIgnoreCase) ||
                 req.Path.StartsWith("/api/sync", StringComparison.OrdinalIgnoreCase)))
            {
                if (!IsTokenValid(req, allowQueryToken: false))
                {
                    await WriteUnauthorizedAsync(stream);
                    return;
                }
                MarkMobileActivity();
                var item = await SaveMobileInboxPayloadAsync(req.Body);
                var respJson = JsonSerializer.Serialize(new { ok = true, id = item.Id, message = "تم استلام الإرسال على جهاز الضابط بنجاح" });
                await WriteHttpResponseAsync(stream, 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(respJson));
                InboxItemReceived?.Invoke(item);
                _ = BroadcastStateAsync();
                return;
            }

            if (req.Method == "GET" && req.Path.StartsWith("/api/sync", StringComparison.OrdinalIgnoreCase))
            {
                if (!IsTokenValid(req, allowQueryToken: false))
                {
                    await WriteUnauthorizedAsync(stream);
                    return;
                }
                MarkMobileActivity();
                var json = await BuildStatusJsonAsync();
                await WriteHttpResponseAsync(stream, 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json));
                return;
            }

            await WriteHttpResponseAsync(stream, 404, "application/json; charset=utf-8", Encoding.UTF8.GetBytes("{\"error\":\"Not Found\"}"));
        }
    }

    private bool IsTokenValid(SimpleHttpRequest req, bool allowQueryToken)
    {
        string? provided = null;
        if (req.Headers.TryGetValue("X-Hisba-Token", out var headerVal) && !string.IsNullOrWhiteSpace(headerVal))
            provided = headerVal.Trim();
        else if (allowQueryToken && !string.IsNullOrWhiteSpace(req.QueryToken))
            provided = req.QueryToken.Trim();

        if (string.IsNullOrEmpty(provided) || string.IsNullOrEmpty(_sessionToken))
            return false;

        var expectedBytes = Encoding.UTF8.GetBytes(_sessionToken);
        var providedBytes = Encoding.UTF8.GetBytes(provided);
        return expectedBytes.Length == providedBytes.Length &&
               CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes);
    }

    private static Task WriteUnauthorizedAsync(NetworkStream stream) =>
        WriteHttpResponseAsync(stream, 401, "application/json; charset=utf-8",
            Encoding.UTF8.GetBytes("{\"error\":\"Unauthorized\",\"message\":\"رمز الجلسة X-Hisba-Token غير صالح أو مفقود\"}"));

    private void MarkMobileActivity()
    {
        bool wasConnected = IsMobileConnected;
        _lastMobileActivityUtc = DateTime.UtcNow;
        if (!wasConnected) StatusChanged?.Invoke();
    }

    private async Task HandleWebSocketClientAsync(NetworkStream stream, string secKey, CancellationToken ct)
    {
        var acceptRaw = secKey.Trim() + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
        var acceptHash = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(acceptRaw)));

        var handshake =
            "HTTP/1.1 101 Switching Protocols\r\n" +
            "Upgrade: websocket\r\n" +
            "Connection: Upgrade\r\n" +
            $"Sec-WebSocket-Accept: {acceptHash}\r\n\r\n";

        await stream.WriteAsync(Encoding.ASCII.GetBytes(handshake), ct);

        var id = Guid.NewGuid();
        _wsClients[id] = stream;
        _lastMobileActivityUtc = DateTime.UtcNow;
        StatusChanged?.Invoke();

        try
        {
            var initialJson = await BuildStatusJsonAsync();
            await stream.WriteAsync(BuildWsTextFrame(initialJson), ct);

            var buf = new byte[1024];
            while (!ct.IsCancellationRequested)
            {
                var read = await stream.ReadAsync(buf, ct);
                if (read <= 0) break;
                _lastMobileActivityUtc = DateTime.UtcNow;
                // Check for close frame (opcode 8)
                if ((buf[0] & 0x0F) == 8) break;
            }
        }
        catch
        {
            // Client disconnected
        }
        finally
        {
            _wsClients.TryRemove(id, out _);
            StatusChanged?.Invoke();
        }
    }

    private async Task<string> BuildStatusJsonAsync()
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        var acct = new AccountingService(db);
        var cycle = await acct.GetOrCreateActiveCycleAsync();
        var summary = await acct.GetDashboardSummaryAsync(cycle.Id, DateTime.Today);
        var pendingInbox = await db.MobileInboxItems.CountAsync(m => !m.IsProcessed);
        var recentInbox = await db.MobileInboxItems
            .OrderByDescending(m => m.Id)
            .Take(5)
            .Select(m => new
            {
                id = m.Id,
                time = m.ReceivedAt.ToString("HH:mm"),
                note = m.Note ?? "صورة فاتورة",
                processed = m.IsProcessed
            })
            .ToListAsync();

        return JsonSerializer.Serialize(new
        {
            buffetTitle = (await db.AppSettings.FirstOrDefaultAsync())?.BuffetTitle ?? "حِسبة — بوفيه مركز تدريب المجندين",
            cycleName = cycle.Name,
            currentFloor = summary.CurrentFloor,
            currentGameyaDebt = summary.CurrentGameyaDebt,
            todayNetCash = summary.TodayNetCashCollected,
            monthNetProfit = summary.MonthNetRealProfit,
            pendingInboxCount = pendingInbox,
            recentInbox
        });
    }

    private async Task<string> BuildTransactionsJsonAsync()
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        var acct = new AccountingService(db);
        var cycle = await acct.GetOrCreateActiveCycleAsync();

        var invoices = await db.Invoices
            .Where(i => i.CycleId == cycle.Id)
            .OrderByDescending(i => i.InvoiceDate)
            .ThenByDescending(i => i.Id)
            .Take(15)
            .Select(i => new
            {
                date = i.InvoiceDate.ToString("yyyy-MM-dd"),
                type = i.SourceType.ToString(),
                statementNumber = i.StatementNumber,
                totalCost = i.TotalCost,
                totalSellValue = i.TotalSellValue
            })
            .ToListAsync();

        var settlements = await db.DailySettlements
            .Where(s => s.CycleId == cycle.Id)
            .OrderByDescending(s => s.Date)
            .Take(10)
            .Select(s => new
            {
                date = s.Date.ToString("yyyy-MM-dd"),
                floorSalesDeducted = s.FloorSalesDeducted,
                netCashCollected = s.NetCashCollected,
                floorAfter = s.FloorAfter
            })
            .ToListAsync();

        return JsonSerializer.Serialize(new { cycleName = cycle.Name, invoices, settlements });
    }

    private async Task<MobileInboxItem> SaveMobileInboxPayloadAsync(byte[] bodyBytes)
    {
        var json = Encoding.UTF8.GetString(bodyBytes);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        string? note = root.TryGetProperty("note", out var nEl) ? nEl.GetString() : null;
        string? sender = root.TryGetProperty("sender", out var sEl) ? sEl.GetString() : "جوال الكاشير";
        int srcType = root.TryGetProperty("sourceType", out var tEl) && tEl.TryGetInt32(out var st) ? st : 1;
        string? imageBase64 = root.TryGetProperty("imageBase64", out var imgEl) ? imgEl.GetString() : null;

        string? savedImagePath = null;
        if (!string.IsNullOrWhiteSpace(imageBase64))
        {
            var commaIdx = imageBase64.IndexOf(',');
            var rawB64 = commaIdx >= 0 ? imageBase64[(commaIdx + 1)..] : imageBase64;
            var imgBytes = Convert.FromBase64String(rawB64);
            var fileName = $"mobile_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..5]}.jpg";
            savedImagePath = Path.Combine(BackupService.GetAttachmentsDirectory(), fileName);
            await File.WriteAllBytesAsync(savedImagePath, imgBytes);
        }

        var item = new MobileInboxItem
        {
            ReceivedAt = DateTime.Now,
            SenderLabel = string.IsNullOrWhiteSpace(sender) ? "جوال الكاشير" : sender.Trim(),
            SourceTypeHint = Enum.IsDefined(typeof(InvoiceSourceType), srcType) ? (InvoiceSourceType)srcType : InvoiceSourceType.Gameya,
            Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim(),
            ImagePath = savedImagePath,
            IsProcessed = false
        };

        await using var db = await _dbFactory.CreateDbContextAsync();
        db.MobileInboxItems.Add(item);
        await db.SaveChangesAsync();
        return item;
    }

    private static byte[] BuildWsTextFrame(string message)
    {
        var payload = Encoding.UTF8.GetBytes(message);
        using var ms = new MemoryStream();
        ms.WriteByte(0x81); // FIN + Text
        if (payload.Length <= 125)
        {
            ms.WriteByte((byte)payload.Length);
        }
        else if (payload.Length <= 65535)
        {
            ms.WriteByte(126);
            ms.WriteByte((byte)((payload.Length >> 8) & 0xFF));
            ms.WriteByte((byte)(payload.Length & 0xFF));
        }
        else
        {
            ms.WriteByte(127);
            var lenBytes = BitConverter.GetBytes((long)payload.Length);
            if (BitConverter.IsLittleEndian) Array.Reverse(lenBytes);
            ms.Write(lenBytes, 0, 8);
        }
        ms.Write(payload, 0, payload.Length);
        return ms.ToArray();
    }

    private sealed class SimpleHttpRequest
    {
        public string Method { get; init; } = "GET";
        public string Path { get; init; } = "/";
        public string? QueryToken { get; init; }
        public Dictionary<string, string> Headers { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public byte[] Body { get; init; } = Array.Empty<byte>();
    }

    private static async Task<SimpleHttpRequest?> ReadHttpRequestAsync(NetworkStream stream, CancellationToken ct)
    {
        using var headerMs = new MemoryStream();
        var buf = new byte[1];
        int match = 0;
        while (headerMs.Length < 16384)
        {
            int n = await stream.ReadAsync(buf, 0, 1, ct);
            if (n <= 0) return null;
            headerMs.WriteByte(buf[0]);
            if ((match == 0 && buf[0] == '\r') ||
                (match == 1 && buf[0] == '\n') ||
                (match == 2 && buf[0] == '\r') ||
                (match == 3 && buf[0] == '\n'))
            {
                match++;
                if (match == 4) break;
            }
            else
            {
                match = buf[0] == '\r' ? 1 : 0;
            }
        }

        var headerText = Encoding.UTF8.GetString(headerMs.ToArray());
        var lines = headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0) return null;

        var firstParts = lines[0].Split(' ');
        if (firstParts.Length < 2) return null;

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < lines.Length; i++)
        {
            var colon = lines[i].IndexOf(':');
            if (colon > 0)
                headers[lines[i][..colon].Trim()] = lines[i][(colon + 1)..].Trim();
        }

        byte[] body = Array.Empty<byte>();
        if (headers.TryGetValue("content-length", out var lenStr) && int.TryParse(lenStr, out var contentLen) && contentLen > 0)
        {
            const int maxBody = 12 * 1024 * 1024;
            if (contentLen > maxBody) return null;
            body = new byte[contentLen];
            int offset = 0;
            while (offset < contentLen)
            {
                int r = await stream.ReadAsync(body, offset, contentLen - offset, ct);
                if (r <= 0) break;
                offset += r;
            }
        }

        var rawPath = firstParts[1];
        var qIdx = rawPath.IndexOf('?');
        var cleanPath = qIdx >= 0 ? rawPath[..qIdx] : rawPath;
        string? queryToken = null;
        if (qIdx >= 0 && qIdx + 1 < rawPath.Length)
        {
            var query = rawPath[(qIdx + 1)..];
            foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = part.IndexOf('=');
                if (eq > 0 && part[..eq].Equals("token", StringComparison.OrdinalIgnoreCase))
                {
                    queryToken = Uri.UnescapeDataString(part[(eq + 1)..]);
                    break;
                }
            }
        }

        return new SimpleHttpRequest
        {
            Method = firstParts[0].ToUpperInvariant(),
            Path = cleanPath,
            QueryToken = queryToken,
            Headers = headers,
            Body = body
        };
    }

    private static async Task WriteHttpResponseAsync(NetworkStream stream, int statusCode, string contentType, byte[] body)
    {
        var statusText = statusCode switch
        {
            200 => "OK",
            204 => "No Content",
            401 => "Unauthorized",
            _ => "Not Found"
        };
        var headers =
            $"HTTP/1.1 {statusCode} {statusText}\r\n" +
            $"Content-Type: {contentType}\r\n" +
            $"Content-Length: {body.Length}\r\n" +
            "Access-Control-Allow-Origin: *\r\n" +
            "Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n" +
            "Access-Control-Allow-Headers: Content-Type, X-Hisba-Token\r\n" +
            "Connection: close\r\n\r\n";

        var hdrBytes = Encoding.ASCII.GetBytes(headers);
        await stream.WriteAsync(hdrBytes);
        if (body.Length > 0)
            await stream.WriteAsync(body);
        await stream.FlushAsync();
    }

    private static string GetMobileWebAppHtml(string sessionToken) => MobileWebAppTemplate
        .Replace("__HISBA_SESSION_TOKEN__", JsonSerializer.Serialize(sessionToken), StringComparison.Ordinal);

    private const string MobileWebAppTemplate = """
<!DOCTYPE html>
<html lang="ar" dir="rtl">
<head>
<meta charset="utf-8" />
<meta name="viewport" content="width=device-width, initial-scale=1.0, maximum-scale=1.0" />
<title>حِسبة | مزامنة الموبايل</title>
<style>
  :root { --bg: #0F172A; --card: #111827; --border: #1E293B; --em: #10B981; --amb: #F59E0B; --cyan: #06B6D4; --txt: #FFFFFF; --sub: #94A3B8; }
  * { box-sizing: border-box; font-family: system-ui, -apple-system, 'Segoe UI', Tahoma, sans-serif; }
  body { margin: 0; background: var(--bg); color: var(--txt); padding: 16px; }
  .wrap { max-width: 480px; margin: 0 auto; }
  .hdr { display: flex; justify-content: space-between; align-items: center; margin-bottom: 14px; }
  .brand { font-size: 20px; font-weight: 800; color: var(--em); }
  .badge { font-size: 12px; padding: 5px 10px; border-radius: 99px; background: rgba(16,185,129,.15); color: var(--em); border: 1px solid rgba(16,185,129,.4); }
  .grid { display: grid; grid-template-columns: 1fr 1fr; gap: 10px; margin-bottom: 14px; }
  .card { background: var(--card); border: 1px solid var(--border); border-radius: 12px; padding: 14px; }
  .lbl { font-size: 12px; color: var(--sub); margin-bottom: 4px; }
  .val { font-size: 18px; font-weight: 800; font-variant-numeric: tabular-nums; }
  .em { color: var(--em); } .amb { color: var(--amb); } .cyan { color: var(--cyan); }
  label { display: block; font-size: 13px; color: var(--sub); margin: 10px 0 6px; }
  select, input[type=text], textarea { width: 100%; background: #0B1120; color: #fff; border: 1px solid var(--border); border-radius: 10px; padding: 10px; font-size: 14px; }
  .btn { width: 100%; background: var(--em); color: #fff; border: 0; border-radius: 10px; padding: 12px; font-size: 15px; font-weight: 700; margin-top: 12px; cursor: pointer; }
  .btn:disabled { opacity: .6; }
  .msg { margin-top: 10px; font-size: 13px; font-weight: 600; color: var(--em); text-align: center; }
  .item { display: flex; justify-content: space-between; padding: 8px 0; border-bottom: 1px solid var(--border); font-size: 13px; }
</style>
</head>
<body>
<div class="wrap">
  <div class="hdr">
    <div>
      <div class="brand">حِسبة | HISBA</div>
      <div id="cycle" style="font-size:12px;color:var(--sub)">جاري التحميل...</div>
    </div>
    <div id="wsBadge" class="badge">● متصل بالشبكة المحلية</div>
  </div>

  <div class="grid">
    <div class="card"><div class="lbl">الأرضية الحالية</div><div id="floor" class="val cyan">0.00 ج.م</div></div>
    <div class="card"><div class="lbl">دين الجمعية</div><div id="debt" class="val amb">0.00 ج.م</div></div>
    <div class="card"><div class="lbl">كاش اليوم</div><div id="cash" class="val">0.00 ج.م</div></div>
    <div class="card"><div class="lbl">ربح الشهر</div><div id="profit" class="val em">0.00 ج.م</div></div>
  </div>

  <div class="card" style="margin-bottom:14px">
    <div style="font-weight:700;margin-bottom:6px">إرسال فاتورة / صورة لجهاز الضابط</div>
    <label>نوع الفاتورة</label>
    <select id="srcType">
      <option value="1">فاتورة جمعية (آجل)</option>
      <option value="2">فاتورة خارجية (بضاعة فورية)</option>
      <option value="3">مصروف تشغيلي (بدون بضاعة)</option>
    </select>
    <label>صورة الفاتورة (كاميرا أو معرض)</label>
    <input id="photo" type="file" accept="image/*" capture="environment" style="color:var(--sub)" />
    <label>ملاحظة أو مبلغ المبيعات اليومية</label>
    <input id="note" type="text" placeholder="مثلاً: فاتورة الجمعية رقم 3 أو مبيعات اليوم..." />
    <button id="sendBtn" class="btn" onclick="sendInbox()">إرسال لجهاز الضابط</button>
    <div id="statusMsg" class="msg"></div>
  </div>

  <div class="card">
    <div style="font-weight:700;margin-bottom:6px">آخر المرسلات</div>
    <div id="recentList" style="color:var(--sub);font-size:13px">لا توجد مرسلات بعد</div>
  </div>
</div>

<script>
const SESSION_TOKEN = __HISBA_SESSION_TOKEN__;
const fmt = n => Number(n || 0).toLocaleString('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 2 }) + ' ج.م';
function applyData(d) {
  document.getElementById('cycle').textContent = d.buffetTitle + ' • ' + d.cycleName;
  document.getElementById('floor').textContent = fmt(d.currentFloor);
  document.getElementById('debt').textContent = fmt(d.currentGameyaDebt);
  document.getElementById('cash').textContent = fmt(d.todayNetCash);
  document.getElementById('profit').textContent = fmt(d.monthNetProfit);
  const list = document.getElementById('recentList');
  if (d.recentInbox && d.recentInbox.length) {
    list.innerHTML = d.recentInbox.map(x => `<div class="item"><span>${x.note}</span><span>${x.time} • ${x.processed ? 'تم الاعتماد' : 'قيد المراجعة'}</span></div>`).join('');
  }
}
async function fetchStatus() {
  try {
    const r = await fetch('/api/status', { headers: { 'X-Hisba-Token': SESSION_TOKEN } });
    if (r.status === 401) {
      document.getElementById('wsBadge').textContent = '● الجلسة منتهية (امسح QR جديد)';
      return;
    }
    if (r.ok) applyData(await r.json());
  } catch {}
}
function connectWs() {
  try {
    const ws = new WebSocket((location.protocol === 'https:' ? 'wss://' : 'ws://') + location.host + '/ws?token=' + encodeURIComponent(SESSION_TOKEN));
    ws.onmessage = e => { try { applyData(JSON.parse(e.data)); } catch {} };
    ws.onclose = () => setTimeout(connectWs, 4000);
  } catch {}
}
function compressImage(file) {
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = ev => {
      const img = new Image();
      img.onload = () => {
        const maxW = 1400;
        const scale = img.width > maxW ? maxW / img.width : 1;
        const c = document.createElement('canvas');
        c.width = img.width * scale; c.height = img.height * scale;
        c.getContext('2d').drawImage(img, 0, 0, c.width, c.height);
        resolve(c.toDataURL('image/jpeg', 0.82));
      };
      img.onerror = reject;
      img.src = ev.target.result;
    };
    reader.onerror = reject;
    reader.readAsDataURL(file);
  });
}
async function sendInbox() {
  const btn = document.getElementById('sendBtn');
  const msg = document.getElementById('statusMsg');
  const file = document.getElementById('photo').files[0];
  const note = document.getElementById('note').value.trim();
  const sourceType = parseInt(document.getElementById('srcType').value, 10);
  if (!file && !note) { msg.textContent = 'اختر صورة أو اكتب ملاحظة أولاً'; return; }
  btn.disabled = true; msg.textContent = 'جاري الإرسال...';
  try {
    const imageBase64 = file ? await compressImage(file) : null;
    const res = await fetch('/api/mobile-inbox', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', 'X-Hisba-Token': SESSION_TOKEN },
      body: JSON.stringify({ note, sourceType, imageBase64, sender: 'جوال الكاشير' })
    });
    if (res.status === 401) {
      msg.textContent = 'انتهت صلاحية الجلسة — امسح كود QR الجديد من جهاز الضابط';
      return;
    }
    const data = await res.json();
    msg.textContent = data.message || 'تم الإرسال بنجاح!';
    document.getElementById('photo').value = '';
    document.getElementById('note').value = '';
    fetchStatus();
  } catch (e) {
    msg.textContent = 'تعذر الإرسال — تأكد من الاتصال بالواي فاي';
  } finally {
    btn.disabled = false;
  }
}
fetchStatus();
connectWs();
setInterval(fetchStatus, 10000);
</script>
</body>
</html>
""";

    public void Dispose()
    {
        Stop();
    }
}
