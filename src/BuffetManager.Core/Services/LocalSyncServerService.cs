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
    private sealed record WsClientEntry(NetworkStream Stream, SemaphoreSlim WriteLock) : IDisposable
    {
        public void Dispose()
        {
            try { Stream.Dispose(); } catch { }
            try { WriteLock.Dispose(); } catch { }
        }
    }

    private const int MaxUploadedImageBytes = 5 * 1024 * 1024;
    private const int MaxConcurrentClients = 32;
    private const int MaxWebSocketClients = 16;
    private const int PreAuthBodyLimitBytes = 64 * 1024;
    private readonly IDbContextFactory<BuffetDbContext> _dbFactory;
    private readonly ConcurrentDictionary<Guid, WsClientEntry> _wsClients = new();
    private readonly SemaphoreSlim _connSemaphore = new(MaxConcurrentClients, MaxConcurrentClients);
    private readonly ConcurrentDictionary<string, (int Count, DateTime WindowStartUtc)> _failedAuthByIp = new();
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Timer? _networkMonitorTimer;
    private bool _networkSubscribed;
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
    public string MachineHostUrl => $"http://{Environment.MachineName}.local:{BoundPort}";
    public string SyncPageUrl => $"{ServerBaseUrl}/hisba-sync?token={Uri.EscapeDataString(_sessionToken)}";
    public bool IsMobileConnected => _wsClients.Count > 0 || (DateTime.UtcNow - _lastMobileActivityUtc).TotalSeconds < 25;
    public int ConnectedClientsCount => Math.Max(_wsClients.Count, IsMobileConnected ? 1 : 0);

    public event Action? StatusChanged;
    public event Action<MobileInboxItem>? InboxItemReceived;
    public event Action<InventoryAudit>? AuditDraftReceived;
    public event Action? ScanJobQueued;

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
            if (_wsClients.TryRemove(kv.Key, out var entry))
                entry.Dispose();
        }
        StatusChanged?.Invoke();
    }

    private static bool IsVirtualOrTunnelAdapter(NetworkInterface ni)
    {
        var desc = $"{ni.Name} {ni.Description}";
        return desc.Contains("Virtual", StringComparison.OrdinalIgnoreCase) ||
               desc.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase) ||
               desc.Contains("VMware", StringComparison.OrdinalIgnoreCase) ||
               desc.Contains("vEthernet", StringComparison.OrdinalIgnoreCase) ||
               desc.Contains("WSL", StringComparison.OrdinalIgnoreCase) ||
               desc.Contains("Docker", StringComparison.OrdinalIgnoreCase) ||
               desc.Contains("Tailscale", StringComparison.OrdinalIgnoreCase) ||
               desc.Contains("WireGuard", StringComparison.OrdinalIgnoreCase) ||
               desc.Contains("TAP-", StringComparison.OrdinalIgnoreCase) ||
               desc.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase) ||
               desc.Contains("Radmin", StringComparison.OrdinalIgnoreCase) ||
               desc.Contains("ZeroTier", StringComparison.OrdinalIgnoreCase) ||
               desc.Contains("Pseudo", StringComparison.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<string> DetectCandidateLanIps()
    {
        var withGateway192 = new List<string>();
        var withGatewayOther = new List<string>();
        var noGateway192 = new List<string>();
        var noGatewayOther = new List<string>();
        var fallback = new List<string>();

        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                if (IsVirtualOrTunnelAdapter(ni)) continue;

                var ipProps = ni.GetIPProperties();
                bool hasIpv4Gateway = ipProps.GatewayAddresses.Any(g =>
                    g.Address.AddressFamily == AddressFamily.InterNetwork &&
                    !IPAddress.IsLoopback(g.Address) &&
                    !g.Address.Equals(IPAddress.Any));
                bool isWifi = ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211;

                foreach (var ua in ipProps.UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(ua.Address))
                        continue;

                    var bytes = ua.Address.GetAddressBytes();
                    if (bytes[0] == 169 && bytes[1] == 254)
                        continue; // Ignore APIPA link-local addresses

                    var ip = ua.Address.ToString();
                    bool is192 = bytes[0] == 192 && bytes[1] == 168;
                    bool isPrivate = is192 || bytes[0] == 10 || (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31);

                    if (hasIpv4Gateway && is192)
                    {
                        if (isWifi) withGateway192.Insert(0, ip);
                        else withGateway192.Add(ip);
                    }
                    else if (hasIpv4Gateway && isPrivate)
                    {
                        if (isWifi) withGatewayOther.Insert(0, ip);
                        else withGatewayOther.Add(ip);
                    }
                    else if (is192)
                    {
                        noGateway192.Add(ip);
                    }
                    else if (isPrivate)
                    {
                        noGatewayOther.Add(ip);
                    }
                    else
                    {
                        fallback.Add(ip);
                    }
                }
            }
        }
        catch
        {
            // Fallback below
        }

        var ordered = withGateway192
            .Concat(withGatewayOther)
            .Concat(noGateway192)
            .Concat(noGatewayOther)
            .Concat(fallback)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (ordered.Count == 0)
        {
            try
            {
                foreach (var addr in Dns.GetHostAddresses(Dns.GetHostName()))
                {
                    if (addr.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(addr))
                    {
                        var bytes = addr.GetAddressBytes();
                        if (!(bytes[0] == 169 && bytes[1] == 254))
                            ordered.Add(addr.ToString());
                    }
                }
            }
            catch { }
        }

        if (ordered.Count == 0)
            ordered.Add("127.0.0.1");

        return ordered;
    }

    public static string DetectLanIpAddress() =>
        DetectCandidateLanIps().FirstOrDefault() ?? "127.0.0.1";

    public void SetLocalIpAddress(string ipAddress)
    {
        if (string.IsNullOrWhiteSpace(ipAddress)) return;
        if (!IPAddress.TryParse(ipAddress.Trim(), out var parsed) || parsed.AddressFamily != AddressFamily.InterNetwork)
            return;

        var normalized = parsed.ToString();
        if (string.Equals(LocalIpAddress, normalized, StringComparison.Ordinal))
            return;

        LocalIpAddress = normalized;
        StatusChanged?.Invoke();
    }

    public bool RefreshLanIpIfChanged()
    {
        var candidates = DetectCandidateLanIps();
        if (candidates.Count == 0)
            return false;

        var current = LocalIpAddress;
        bool currentStillValid = !string.Equals(current, "127.0.0.1", StringComparison.Ordinal) &&
                                 candidates.Contains(current, StringComparer.Ordinal);
        if (currentStillValid)
            return false;

        var nextIp = candidates[0];
        if (string.Equals(current, nextIp, StringComparison.Ordinal))
            return false;

        LocalIpAddress = nextIp;
        StatusChanged?.Invoke();
        return true;
    }

    private void OnNetworkAddressChanged(object? sender, EventArgs e)
    {
        if (!IsRunning) return;
        _ = Task.Run(() =>
        {
            try { RefreshLanIpIfChanged(); }
            catch { }
        });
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

        if (!_networkSubscribed)
        {
            NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
            _networkSubscribed = true;
        }
        _networkMonitorTimer?.Dispose();
        _networkMonitorTimer = new Timer(_ =>
        {
            if (IsRunning)
            {
                try { RefreshLanIpIfChanged(); }
                catch { }
            }
        }, null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));

        _ = Task.Run(() => AcceptLoopAsync(_cts.Token));
        StatusChanged?.Invoke();
    }

    public void Stop()
    {
        if (_networkSubscribed)
        {
            NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
            _networkSubscribed = false;
        }
        try { _networkMonitorTimer?.Dispose(); } catch { }
        _networkMonitorTimer = null;

        if (!IsRunning && _cts == null && _listener == null) return;
        IsRunning = false;
        try { _cts?.Cancel(); } catch { }
        try { _cts?.Dispose(); } catch { }
        _cts = null;
        try { _listener?.Stop(); } catch { }
        _listener = null;
        foreach (var kv in _wsClients.ToArray())
        {
            if (_wsClients.TryRemove(kv.Key, out var removed))
            {
                try { removed.Dispose(); } catch { }
            }
        }
        StatusChanged?.Invoke();
    }

    public async Task BroadcastStateAsync()
    {
        if (_wsClients.IsEmpty) return;
        try
        {
            var json = await BuildStatusJsonAsync();
            var frame = BuildWsTextFrame(json);
            foreach (var kv in _wsClients.ToArray())
            {
                var entry = kv.Value;
                try
                {
                    await entry.WriteLock.WaitAsync();
                    try
                    {
                        await entry.Stream.WriteAsync(frame);
                    }
                    finally
                    {
                        entry.WriteLock.Release();
                    }
                }
                catch
                {
                    if (_wsClients.TryRemove(kv.Key, out var removed))
                        removed.Dispose();
                }
            }
        }
        catch
        {
            // Keep broadcast safe against transient DB read failures
        }
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener != null)
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync(ct);
                if (!await _connSemaphore.WaitAsync(0, ct))
                {
                    client.Dispose();
                    continue;
                }
                _ = Task.Run(async () =>
                {
                    try { await HandleClientAsync(client, ct); }
                    finally { try { _connSemaphore.Release(); } catch { } }
                }, ct);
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

    private bool IsIpRateLimited(string remoteIp)
    {
        if (string.IsNullOrEmpty(remoteIp)) return false;
        if (_failedAuthByIp.TryGetValue(remoteIp, out var entry))
        {
            if ((DateTime.UtcNow - entry.WindowStartUtc).TotalSeconds <= 60)
                return entry.Count >= 12;
            _failedAuthByIp.TryRemove(remoteIp, out _);
        }
        return false;
    }

    private void RecordFailedAuth(string remoteIp)
    {
        if (string.IsNullOrEmpty(remoteIp)) return;
        var now = DateTime.UtcNow;
        _failedAuthByIp.AddOrUpdate(
            remoteIp,
            _ => (1, now),
            (_, old) => (now - old.WindowStartUtc).TotalSeconds > 60 ? (1, now) : (old.Count + 1, old.WindowStartUtc));
    }

    private void ClearFailedAuth(string remoteIp)
    {
        if (!string.IsNullOrEmpty(remoteIp))
            _failedAuthByIp.TryRemove(remoteIp, out _);
    }

    private string? GetAllowedCorsOrigin(Dictionary<string, string> headers)
    {
        if (!headers.TryGetValue("origin", out var origin) || string.IsNullOrWhiteSpace(origin))
            return null;
        if (Uri.TryCreate(origin.Trim(), UriKind.Absolute, out var uri))
        {
            if (uri.Port == BoundPort &&
                (string.Equals(uri.Host, LocalIpAddress, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(uri.Host, "127.0.0.1", StringComparison.OrdinalIgnoreCase)))
            {
                return $"{uri.Scheme}://{uri.Authority}";
            }
        }
        return null;
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            string? corsOrigin = null;
            try
            {
                client.ReceiveTimeout = 15000;
                client.SendTimeout = 15000;
                var remoteIp = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? string.Empty;
                using var stream = client.GetStream();

                if (IsIpRateLimited(remoteIp))
                {
                    // Drain pending request bytes briefly so Windows TCP stack sends FIN rather than RST
                    try
                    {
                        using var drainCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        drainCts.CancelAfter(50);
                        var drainBuf = new byte[2048];
                        if (client.Available > 0 || stream.DataAvailable)
                            _ = await stream.ReadAsync(drainBuf, drainCts.Token);
                        else
                        {
                            await Task.Delay(5, drainCts.Token);
                            if (client.Available > 0)
                                _ = await stream.ReadAsync(drainBuf, drainCts.Token);
                        }
                    }
                    catch { }

                    await WriteHttpResponseAsync(stream, 429, "application/json; charset=utf-8",
                        Encoding.UTF8.GetBytes("{\"error\":\"TooManyRequests\",\"message\":\"محاولات دخول متكررة، انتظر دقيقة\"}"));
                    try { client.Client.Shutdown(SocketShutdown.Send); } catch { }
                    return;
                }

                using var reqTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                reqTimeoutCts.CancelAfter(TimeSpan.FromSeconds(20));

                SimpleHttpRequest? req;
                try
                {
                    req = await ReadHttpRequestAsync(stream, PreAuthBodyLimitBytes, (path, hdrs, _) =>
                    {
                        if (!path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase))
                            return false;
                        hdrs.TryGetValue("X-Hisba-Token", out var hTok);
                        return IsRawTokenValid(hTok);
                    }, reqTimeoutCts.Token);
                }
                catch (UnauthorizedAccessException)
                {
                    await WriteUnauthorizedAsync(stream, remoteIp);
                    return;
                }
                catch (InvalidOperationException ex) when (ex.Message == "PayloadTooLarge")
                {
                    await WriteHttpResponseAsync(stream, 413, "application/json; charset=utf-8",
                        Encoding.UTF8.GetBytes("{\"error\":\"PayloadTooLarge\",\"message\":\"حجم الطلب يتجاوز الحد الأقصى المسموح\"}"));
                    return;
                }
                catch (FormatException)
                {
                    await WriteHttpResponseAsync(stream, 400, "application/json; charset=utf-8",
                        Encoding.UTF8.GetBytes("{\"error\":\"BadRequest\",\"message\":\"طلب HTTP غير صالح\"}"));
                    return;
                }
                if (req == null) return;

                corsOrigin = GetAllowedCorsOrigin(req.Headers);

                if (req.Method == "OPTIONS")
                {
                    await WriteHttpResponseAsync(stream, 204, "text/plain", Array.Empty<byte>(), corsOrigin);
                    return;
                }

                // WebSocket upgrade on /ws (requires ?token=... or X-Hisba-Token, Upgrade header, valid 16-byte key, and local Origin if present)
                if (req.Path.StartsWith("/ws", StringComparison.OrdinalIgnoreCase) &&
                    req.Headers.TryGetValue("sec-websocket-key", out var wsKey))
                {
                    if (!req.Headers.TryGetValue("upgrade", out var upg) || !upg.Contains("websocket", StringComparison.OrdinalIgnoreCase))
                    {
                        await WriteHttpResponseAsync(stream, 400, "text/plain", Array.Empty<byte>(), corsOrigin);
                        return;
                    }
                    if (req.Headers.ContainsKey("origin") && corsOrigin == null)
                    {
                        await WriteUnauthorizedAsync(stream, remoteIp, corsOrigin);
                        return;
                    }
                    bool validWsKey = false;
                    try { validWsKey = Convert.FromBase64String(wsKey.Trim()).Length == 16; } catch { }
                    if (!validWsKey)
                    {
                        await WriteHttpResponseAsync(stream, 400, "text/plain", Array.Empty<byte>(), corsOrigin);
                        return;
                    }
                    if (!IsTokenValid(req, allowQueryToken: true))
                    {
                        await WriteUnauthorizedAsync(stream, remoteIp, corsOrigin);
                        return;
                    }
                    if (_wsClients.Count >= MaxWebSocketClients)
                    {
                        await WriteHttpResponseAsync(stream, 429, "text/plain", Array.Empty<byte>(), corsOrigin);
                        return;
                    }
                    ClearFailedAuth(remoteIp);
                    await HandleWebSocketClientAsync(stream, wsKey, ct);
                    return;
                }

            if (req.Path.Equals("/hisba-sync/manifest.json", StringComparison.OrdinalIgnoreCase))
            {
                var manifestBytes = ReadEmbeddedPwaBytes("manifest.json");
                await WriteHttpResponseAsync(stream, 200, "application/manifest+json; charset=utf-8", manifestBytes);
                return;
            }

            if (req.Path.Equals("/hisba-sync/sw.js", StringComparison.OrdinalIgnoreCase))
            {
                var swBytes = ReadEmbeddedPwaBytes("sw.js");
                await WriteHttpResponseAsync(stream, 200, "application/javascript; charset=utf-8", swBytes);
                return;
            }

            if (req.Path.Equals("/hisba-sync/icon.svg", StringComparison.OrdinalIgnoreCase))
            {
                var iconBytes = ReadEmbeddedPwaBytes("icon.svg");
                await WriteHttpResponseAsync(stream, 200, "image/svg+xml; charset=utf-8", iconBytes);
                return;
            }

            if (req.Path.Equals("/hisba-sync/html5-qrcode.min.js", StringComparison.OrdinalIgnoreCase))
            {
                var qrBytes = ReadEmbeddedPwaBytes("html5-qrcode.min.js");
                await WriteHttpResponseAsync(stream, 200, "application/javascript; charset=utf-8", qrBytes);
                return;
            }

            if (req.Path.Equals("/", StringComparison.OrdinalIgnoreCase) ||
                req.Path.Equals("/hisba-sync", StringComparison.OrdinalIgnoreCase) ||
                req.Path.Equals("/hisba-sync/", StringComparison.OrdinalIgnoreCase))
            {
                if (!IsTokenValid(req, allowQueryToken: true))
                {
                    var unauthHtml = Encoding.UTF8.GetBytes(
                        "<!DOCTYPE html><html lang=\"ar\" dir=\"rtl\"><head><meta charset=\"utf-8\"/><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"/></head>" +
                        "<body style=\"background:#0F172A;color:#F8FAFC;font-family:system-ui,sans-serif;text-align:center;padding:32px\">" +
                        "<div style=\"max-width:420px;margin:auto;background:#1E293B;border:1px solid #334155;border-radius:16px;padding:24px\">" +
                        "<h2 style=\"color:#F59E0B;margin-top:0\">الجلسة منتهية أو غير مصرح بالوصول</h2>" +
                        "<p style=\"color:#94A3B8;font-size:14px\">يُرجى إعادة مسح كود QR من برنامج حِسبة، أو لصق رمز الجلسة (Session Token) أدناه:</p>" +
                        "<form onsubmit=\"event.preventDefault();var t=document.getElementById('tok').value.trim();if(t)location.href='/hisba-sync?token='+encodeURIComponent(t);\">" +
                        "<input id=\"tok\" type=\"text\" placeholder=\"ألصق رمز الجلسة هنا...\" style=\"width:100%;padding:10px;border-radius:8px;border:1px solid #334155;background:#0F172A;color:#fff;margin-bottom:10px;text-align:center\" />" +
                        "<button type=\"submit\" style=\"width:100%;padding:12px;border:none;border-radius:10px;background:#10B981;color:#0F172A;font-weight:700\">فتح المزامنة</button>" +
                        "</form></div></body></html>");
                    RecordFailedAuth(remoteIp);
                    await WriteHttpResponseAsync(stream, 401, "text/html; charset=utf-8", unauthHtml);
                    return;
                }
                MarkMobileActivity();
                var html = Encoding.UTF8.GetBytes(GetMobileWebAppHtml(_sessionToken));
                await WriteHttpResponseAsync(stream, 200, "text/html; charset=utf-8", html);
                return;
            }

            if (req.Method == "GET" && req.Path.StartsWith("/api/catalog/by-barcode/", StringComparison.OrdinalIgnoreCase))
            {
                if (!IsTokenValid(req, allowQueryToken: false))
                {
                    await WriteUnauthorizedAsync(stream, remoteIp);
                    return;
                }
                MarkMobileActivity();
                var rawCode = Uri.UnescapeDataString(req.Path["/api/catalog/by-barcode/".Length..]);
                var normalizedCode = BarcodeService.NormalizeBarcode(rawCode);
                if (string.IsNullOrEmpty(normalizedCode))
                {
                    await WriteHttpResponseAsync(stream, 400, "application/json; charset=utf-8",
                        Encoding.UTF8.GetBytes("{\"error\":\"BadRequest\",\"message\":\"الباركود فارغ أو غير صالح\"}"));
                    return;
                }
                var json = await FindCatalogItemByBarcodeJsonAsync(normalizedCode);
                if (json == null)
                {
                    var notFound = JsonSerializer.Serialize(new { found = false, barcode = normalizedCode },
                        new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
                    await WriteHttpResponseAsync(stream, 404, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(notFound));
                    return;
                }
                await WriteHttpResponseAsync(stream, 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json));
                return;
            }

            if (req.Method == "POST" && req.Path.Equals("/api/catalog/bind-barcode", StringComparison.OrdinalIgnoreCase))
            {
                if (!IsTokenValid(req, allowQueryToken: false))
                {
                    await WriteUnauthorizedAsync(stream, remoteIp);
                    return;
                }
                MarkMobileActivity();
                try
                {
                    var respJson = await BindCatalogBarcodeFromBodyAsync(req.Body);
                    await WriteHttpResponseAsync(stream, 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(respJson));
                    _ = BroadcastStateAsync();
                }
                catch (InvalidOperationException ex) when (ex.Message.Contains("مرتبط بالفعل"))
                {
                    var errJson = JsonSerializer.Serialize(new { error = "Conflict", message = ex.Message },
                        new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
                    await WriteHttpResponseAsync(stream, 409, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(errJson));
                }
                catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException)
                {
                    var errJson = JsonSerializer.Serialize(new { error = "BadRequest", message = ex.Message },
                        new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
                    await WriteHttpResponseAsync(stream, 400, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(errJson));
                }
                return;
            }

            if (req.Method == "POST" && req.Path.Equals("/api/barcode/decode-image", StringComparison.OrdinalIgnoreCase))
            {
                if (!IsTokenValid(req, allowQueryToken: false))
                {
                    await WriteUnauthorizedAsync(stream, remoteIp);
                    return;
                }
                MarkMobileActivity();
                try
                {
                    var respJson = await DecodeBarcodeFromImageBodyAsync(req.Body);
                    await WriteHttpResponseAsync(stream, 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(respJson));
                }
                catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException)
                {
                    var errJson = JsonSerializer.Serialize(new { error = "BadRequest", message = ex.Message },
                        new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
                    await WriteHttpResponseAsync(stream, 400, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(errJson));
                }
                return;
            }

            if (req.Path.StartsWith("/api/catalog", StringComparison.OrdinalIgnoreCase))
            {
                if (!IsTokenValid(req, allowQueryToken: false))
                {
                    await WriteUnauthorizedAsync(stream, remoteIp);
                    return;
                }
                MarkMobileActivity();
                var json = await BuildCatalogJsonAsync(req.QuerySearch);
                await WriteHttpResponseAsync(stream, 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json));
                return;
            }

            if (req.Method == "POST" && req.Path.StartsWith("/api/sync/invoice-photo", StringComparison.OrdinalIgnoreCase))
            {
                if (!IsTokenValid(req, allowQueryToken: false))
                {
                    await WriteUnauthorizedAsync(stream, remoteIp);
                    return;
                }
                MarkMobileActivity();
                try
                {
                    var (item, job) = await SaveMobilePhotoAndOptionalQueueAsync(req.Body);
                    var respJson = JsonSerializer.Serialize(new
                    {
                        ok = true,
                        id = item.Id,
                        queuedJobId = job?.Id,
                        message = job != null
                            ? "تم استلام الصورة وإضافتها لطابور الذكاء الاصطناعي"
                            : "تم استلام الفاتورة على جهاز الضابط بنجاح"
                    });
                    await WriteHttpResponseAsync(stream, 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(respJson));
                    InboxItemReceived?.Invoke(item);
                    _ = BroadcastStateAsync();
                }
                catch (InvalidOperationException ex) when (ex.Message.Contains("5 MB"))
                {
                    await WriteHttpResponseAsync(stream, 413, "application/json; charset=utf-8",
                        Encoding.UTF8.GetBytes("{\"error\":\"PayloadTooLarge\",\"message\":\"حجم الصورة يتجاوز الحد الأقصى (5 MB)\"}"));
                }
                catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException or InvalidOperationException)
                {
                    await WriteHttpResponseAsync(stream, 400, "application/json; charset=utf-8",
                        Encoding.UTF8.GetBytes("{\"error\":\"BadRequest\",\"message\":\"تنسيق البيانات المرسلة غير صالح\"}"));
                }
                return;
            }

            if (req.Method == "POST" && req.Path.StartsWith("/api/sync/audit-draft", StringComparison.OrdinalIgnoreCase))
            {
                if (!IsTokenValid(req, allowQueryToken: false))
                {
                    await WriteUnauthorizedAsync(stream, remoteIp);
                    return;
                }
                MarkMobileActivity();
                try
                {
                    var (audit, inboxItem) = await SaveMobileAuditDraftAsync(req.Body);
                    var respJson = JsonSerializer.Serialize(new
                    {
                        ok = true,
                        auditId = audit.Id,
                        message = "تم حفظ مسودة الجرد وإرسالها للمراجعة على جهاز الضابط"
                    });
                    await WriteHttpResponseAsync(stream, 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(respJson));
                    AuditDraftReceived?.Invoke(audit);
                    _ = BroadcastStateAsync();
                }
                catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException or InvalidOperationException)
                {
                    await WriteHttpResponseAsync(stream, 400, "application/json; charset=utf-8",
                        Encoding.UTF8.GetBytes("{\"error\":\"BadRequest\",\"message\":\"بيانات مسودة الجرد غير صالحة\"}"));
                }
                return;
            }

            if (req.Path.StartsWith("/api/status", StringComparison.OrdinalIgnoreCase) ||
                req.Path.StartsWith("/api/metrics", StringComparison.OrdinalIgnoreCase))
            {
                if (!IsTokenValid(req, allowQueryToken: false))
                {
                    await WriteUnauthorizedAsync(stream, remoteIp);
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
                    await WriteUnauthorizedAsync(stream, remoteIp);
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
                    await WriteUnauthorizedAsync(stream, remoteIp);
                    return;
                }
                MarkMobileActivity();
                try
                {
                    var item = await SaveMobileInboxPayloadAsync(req.Body);
                    var respJson = JsonSerializer.Serialize(new { ok = true, id = item.Id, message = "تم استلام الإرسال على جهاز الضابط بنجاح" });
                    await WriteHttpResponseAsync(stream, 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(respJson));
                    InboxItemReceived?.Invoke(item);
                    _ = BroadcastStateAsync();
                }
                catch (InvalidOperationException ex) when (ex.Message.Contains("5 MB"))
                {
                    await WriteHttpResponseAsync(stream, 413, "application/json; charset=utf-8",
                        Encoding.UTF8.GetBytes("{\"error\":\"PayloadTooLarge\",\"message\":\"حجم الصورة يتجاوز الحد الأقصى (5 MB)\"}"));
                }
                catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException or InvalidOperationException)
                {
                    await WriteHttpResponseAsync(stream, 400, "application/json; charset=utf-8",
                        Encoding.UTF8.GetBytes("{\"error\":\"BadRequest\",\"message\":\"تنسيق البيانات المرسلة غير صالح\"}"));
                }
                return;
            }

            if (req.Method == "GET" && req.Path.StartsWith("/api/sync", StringComparison.OrdinalIgnoreCase))
            {
                if (!IsTokenValid(req, allowQueryToken: false))
                {
                    await WriteUnauthorizedAsync(stream, remoteIp);
                    return;
                }
                MarkMobileActivity();
                var json = await BuildStatusJsonAsync();
                await WriteHttpResponseAsync(stream, 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json));
                return;
            }

                await WriteHttpResponseAsync(stream, 404, "application/json; charset=utf-8", Encoding.UTF8.GetBytes("{\"error\":\"Not Found\"}"));
            }
            catch (OperationCanceledException)
            {
                // Server shutting down or request timed out
            }
            catch (Exception ex)
            {
                AppLogger.LogWarning("LocalSyncServer.HandleClient", ex.Message);
            }
        }
    }

    private bool IsTokenValid(SimpleHttpRequest req, bool allowQueryToken)
    {
        string? provided = null;
        if (req.Headers.TryGetValue("X-Hisba-Token", out var headerVal) && !string.IsNullOrWhiteSpace(headerVal))
            provided = headerVal.Trim();
        else if (allowQueryToken && !string.IsNullOrWhiteSpace(req.QueryToken))
            provided = req.QueryToken.Trim();

        return IsRawTokenValid(provided);
    }

    private bool IsRawTokenValid(string? provided)
    {
        if (string.IsNullOrWhiteSpace(provided) || string.IsNullOrEmpty(_sessionToken))
            return false;

        var expectedBytes = Encoding.UTF8.GetBytes(_sessionToken);
        var providedBytes = Encoding.UTF8.GetBytes(provided.Trim());
        return expectedBytes.Length == providedBytes.Length &&
               CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes);
    }

    private Task WriteUnauthorizedAsync(NetworkStream stream, string remoteIp, string? corsOrigin = null)
    {
        RecordFailedAuth(remoteIp);
        return WriteHttpResponseAsync(stream, 401, "application/json; charset=utf-8",
            Encoding.UTF8.GetBytes("{\"error\":\"Unauthorized\",\"message\":\"رمز الجلسة X-Hisba-Token غير صالح أو مفقود\"}"), corsOrigin);
    }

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
        var entry = new WsClientEntry(stream, new SemaphoreSlim(1, 1));
        _wsClients[id] = entry;
        _lastMobileActivityUtc = DateTime.UtcNow;
        StatusChanged?.Invoke();

        try
        {
            var initialJson = await BuildStatusJsonAsync();
            await entry.WriteLock.WaitAsync(ct);
            try
            {
                await stream.WriteAsync(BuildWsTextFrame(initialJson), ct);
            }
            finally
            {
                entry.WriteLock.Release();
            }

            var buf = new byte[1024];
            while (!ct.IsCancellationRequested)
            {
                using var idleCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                idleCts.CancelAfter(TimeSpan.FromMinutes(5));
                var read = await stream.ReadAsync(buf, idleCts.Token);
                if (read <= 0) break;
                _lastMobileActivityUtc = DateTime.UtcNow;
                int opcode = buf[0] & 0x0F;
                if (opcode == 8)
                {
                    await entry.WriteLock.WaitAsync(ct);
                    try
                    {
                        await stream.WriteAsync(new byte[] { 0x88, 0x00 }, ct);
                    }
                    finally
                    {
                        entry.WriteLock.Release();
                    }
                    break;
                }
                if (opcode == 9)
                {
                    byte[] pongFrame = BuildWsPongFrame(buf, read);
                    await entry.WriteLock.WaitAsync(ct);
                    try
                    {
                        await stream.WriteAsync(pongFrame, ct);
                    }
                    finally
                    {
                        entry.WriteLock.Release();
                    }
                }
            }
        }
        catch
        {
            // Client disconnected
        }
        finally
        {
            if (_wsClients.TryRemove(id, out var removed))
                removed.Dispose();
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

    private async Task<string> BuildCatalogJsonAsync(string? query)
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        var items = await db.CatalogItems
            .Include(c => c.Category)
            .Where(c => c.IsActive)
            .OrderBy(c => c.Name)
            .ToListAsync();

        if (!string.IsNullOrWhiteSpace(query))
        {
            var trimmedQ = query.Trim();
            var norm = GeminiInvoiceScannerService.NormalizeArabic(trimmedQ);
            var normBarcode = BarcodeService.NormalizeBarcode(trimmedQ);
            items = items
                .Where(c =>
                    (!string.IsNullOrEmpty(normBarcode) && string.Equals(c.Barcode, normBarcode, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrEmpty(c.Barcode) && c.Barcode.Contains(trimmedQ, StringComparison.OrdinalIgnoreCase)) ||
                    GeminiInvoiceScannerService.NormalizeArabic(c.Name).Contains(norm, StringComparison.Ordinal))
                .ToList();
        }

        return JsonSerializer.Serialize(items.Take(500).Select(c => new
        {
            id = c.Id,
            name = c.Name,
            barcode = c.Barcode,
            categoryName = c.Category?.Name ?? "عام",
            pricingMode = c.PricingMode.ToString(),
            unitsPerPack = c.UnitsPerPack,
            defaultCostPrice = c.DefaultCostPrice,
            defaultSellPrice = c.DefaultSellPrice
        }), new JsonSerializerOptions
        {
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
    }

    private async Task<string?> FindCatalogItemByBarcodeJsonAsync(string normalizedBarcode)
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        var item = await db.CatalogItems
            .AsNoTracking()
            .Include(c => c.Category)
            .FirstOrDefaultAsync(c => c.Barcode == normalizedBarcode);
        if (item == null)
            return null;

        return JsonSerializer.Serialize(new
        {
            found = true,
            barcode = item.Barcode,
            item = new
            {
                id = item.Id,
                name = item.Name,
                barcode = item.Barcode,
                categoryName = item.Category?.Name ?? "عام",
                pricingMode = item.PricingMode.ToString(),
                unitsPerPack = item.UnitsPerPack,
                defaultCostPrice = item.DefaultCostPrice,
                defaultSellPrice = item.DefaultSellPrice
            }
        }, new JsonSerializerOptions
        {
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
    }

    private async Task<string> BindCatalogBarcodeFromBodyAsync(byte[] bodyBytes)
    {
        var json = Encoding.UTF8.GetString(bodyBytes);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (!root.TryGetProperty("catalogItemId", out var idEl) || !idEl.TryGetInt32(out var catalogItemId))
            throw new InvalidOperationException("معرف الصنف غير موجود.");

        string? rawBarcode = root.TryGetProperty("barcode", out var bcEl) ? bcEl.GetString() : null;
        if (string.IsNullOrWhiteSpace(BarcodeService.NormalizeBarcode(rawBarcode)))
            throw new InvalidOperationException("قيمة الباركود مطلوبة.");

        await using var db = await _dbFactory.CreateDbContextAsync();
        var ledger = new CoreLedgerService(db);
        var updated = await ledger.BindCatalogBarcodeAsync(catalogItemId, rawBarcode);

        return JsonSerializer.Serialize(new
        {
            ok = true,
            id = updated.Id,
            name = updated.Name,
            barcode = updated.Barcode
        }, new JsonSerializerOptions
        {
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
    }

    private async Task<string> DecodeBarcodeFromImageBodyAsync(byte[] bodyBytes)
    {
        var json = Encoding.UTF8.GetString(bodyBytes);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        string? imageBase64 = root.TryGetProperty("imageBase64", out var b64El) ? b64El.GetString() : null;
        if (string.IsNullOrWhiteSpace(imageBase64))
            throw new InvalidOperationException("بيانات الصورة مطلوبة.");

        var raw = imageBase64.Contains(',') ? imageBase64.Split(',')[1] : imageBase64;
        var bytes = Convert.FromBase64String(raw);
        if (bytes.Length > MaxUploadedImageBytes)
            throw new InvalidOperationException("حجم الصورة يتجاوز الحد الأقصى (5 MB).");
        if (DetectSupportedImageExtension(bytes) == null)
            throw new FormatException("صيغة الصورة غير مدعومة (يُسمح بـ JPG أو PNG أو WEBP فقط).");

        var code = BarcodeService.DecodeBarcodeFromImageBytes(bytes);
        if (string.IsNullOrEmpty(code))
        {
            return JsonSerializer.Serialize(new { found = false, barcode = (string?)null },
                new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        }

        await using var db = await _dbFactory.CreateDbContextAsync();
        var item = await db.CatalogItems
            .AsNoTracking()
            .Include(c => c.Category)
            .FirstOrDefaultAsync(c => c.Barcode == code);

        return JsonSerializer.Serialize(new
        {
            found = item != null,
            barcode = code,
            item = item == null ? null : new
            {
                id = item.Id,
                name = item.Name,
                barcode = item.Barcode,
                categoryName = item.Category?.Name ?? "عام",
                pricingMode = item.PricingMode.ToString(),
                unitsPerPack = item.UnitsPerPack,
                defaultCostPrice = item.DefaultCostPrice,
                defaultSellPrice = item.DefaultSellPrice
            }
        }, new JsonSerializerOptions
        {
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
    }

    private async Task<(MobileInboxItem Item, PendingScanJob? QueuedJob)> SaveMobilePhotoAndOptionalQueueAsync(byte[] bodyBytes)
    {
        var item = await SaveMobileInboxPayloadAsync(bodyBytes);
        PendingScanJob? queuedJob = null;

        var json = Encoding.UTF8.GetString(bodyBytes);
        using var doc = JsonDocument.Parse(json);
        bool enqueueAi = doc.RootElement.TryGetProperty("enqueueAi", out var eqEl) && eqEl.ValueKind == JsonValueKind.True;

        if (enqueueAi && !string.IsNullOrWhiteSpace(item.ImagePath) && File.Exists(item.ImagePath))
        {
            var queueCopy = BackupService.SaveScanQueueCopy(item.ImagePath);
            queuedJob = new PendingScanJob
            {
                ImageFilePath = queueCopy,
                CreatedAtUtc = DateTime.UtcNow,
                Status = PendingScanStatus.Queued,
                SourceTypeHint = item.SourceTypeHint,
                Notes = item.Note,
                MobileInboxItemId = item.Id
            };
            await using var db = await _dbFactory.CreateDbContextAsync();
            db.PendingScanJobs.Add(queuedJob);
            await db.SaveChangesAsync();
            ScanJobQueued?.Invoke();
        }

        return (item, queuedJob);
    }

    private async Task<(InventoryAudit Audit, MobileInboxItem InboxNotification)> SaveMobileAuditDraftAsync(byte[] bodyBytes)
    {
        var json = Encoding.UTF8.GetString(bodyBytes);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        decimal actualFloor = root.TryGetProperty("actualFloor", out var afEl) && afEl.TryGetDecimal(out var af) ? af : 0m;
        if (actualFloor < 0m)
            throw new InvalidOperationException("قيمة الجرد الفعلي لا يمكن أن تكون سالبة.");
        string? notes = root.TryGetProperty("notes", out var nEl) ? nEl.GetString() : null;
        if (notes != null && notes.Length > 500) notes = notes[..500];
        string? countedBy = root.TryGetProperty("countedBy", out var cbEl) ? cbEl.GetString() : "جوال الكاشير";
        if (countedBy != null && countedBy.Length > 80) countedBy = countedBy[..80];

        await using var db = await _dbFactory.CreateDbContextAsync();
        var actor = string.IsNullOrWhiteSpace(countedBy) ? "جوال الكاشير" : countedBy.Trim();
        using var _auditActorScope = db.BeginAuditActorScope(actor);
        var acct = new AccountingService(db);
        var cycle = await acct.GetOrCreateActiveCycleAsync();
        var expectedFloor = await acct.ComputeFloorBalanceAsync(cycle.Id);

        var auditLines = new List<InventoryAuditLine>();
        if (root.TryGetProperty("countedItems", out var itemsEl) || root.TryGetProperty("items", out itemsEl))
        {
            if (itemsEl.ValueKind == JsonValueKind.Array)
            {
                var catalogLookup = await db.CatalogItems.AsNoTracking().ToDictionaryAsync(c => c.Id);
                foreach (var entry in itemsEl.EnumerateArray())
                {
                    int? catId = null;
                    if (entry.TryGetProperty("catalogItemId", out var idEl) && idEl.TryGetInt32(out var cid))
                        catId = cid;
                    else if (entry.TryGetProperty("id", out var idEl2) && idEl2.TryGetInt32(out var cid2))
                        catId = cid2;

                    decimal qty = 0m;
                    if (entry.TryGetProperty("quantity", out var qEl) && qEl.TryGetDecimal(out var qv))
                        qty = qv;
                    else if (entry.TryGetProperty("actualQuantity", out var qEl2) && qEl2.TryGetDecimal(out var qv2))
                        qty = qv2;

                    if (qty < 0m) continue;
                    CatalogItem? catItem = catId.HasValue && catalogLookup.TryGetValue(catId.Value, out var found) ? found : null;
                    var name = entry.TryGetProperty("name", out var nmEl) && nmEl.ValueKind == JsonValueKind.String
                        ? nmEl.GetString()
                        : catItem?.Name;
                    if (string.IsNullOrWhiteSpace(name)) continue;

                    var unitCost = catItem?.DefaultCostPrice ?? 0m;
                    var unitSell = catItem?.DefaultSellPrice ?? 0m;
                    auditLines.Add(new InventoryAuditLine
                    {
                        CatalogItemId = catItem?.Id,
                        ItemName = name.Trim(),
                        ExpectedQty = 0m,
                        ActualQty = qty,
                        UnitCostValue = unitCost,
                        UnitSellValue = unitSell,
                        VarianceAmount = Math.Round(qty * unitSell, 2)
                    });
                }

                if (actualFloor <= 0m && auditLines.Count > 0)
                    actualFloor = auditLines.Sum(l => l.VarianceAmount);
            }
        }

        var audit = new InventoryAudit
        {
            CycleId = cycle.Id,
            AuditDate = DateTime.Today,
            ExpectedFloor = expectedFloor,
            ActualFloor = actualFloor,
            Variance = actualFloor - expectedFloor,
            IsDraft = true,
            DraftDetailsJson = json.Length > 512 * 1024 ? json[..(512 * 1024)] : json,
            Notes = string.IsNullOrWhiteSpace(notes) ? $"مسودة جرد ميداني من {countedBy}" : notes.Trim(),
            Lines = auditLines
        };
        db.InventoryAudits.Add(audit);

        var inbox = new MobileInboxItem
        {
            ReceivedAt = DateTime.Now,
            CycleId = cycle.Id,
            SenderLabel = string.IsNullOrWhiteSpace(countedBy) ? "جوال الكاشير" : countedBy.Trim(),
            SourceTypeHint = InvoiceSourceType.Gameya,
            Note = $"[مسودة جرد ميداني #{cycle.Name}] الفعلي: {actualFloor:N2} ج — {audit.Notes}",
            IsProcessed = true
        };
        db.MobileInboxItems.Add(inbox);
        await db.SaveChangesAsync();

        return (audit, inbox);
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
            if (imgBytes.Length > MaxUploadedImageBytes)
                throw new InvalidOperationException("حجم الصورة يتجاوز الحد الأقصى المسموح (5 MB).");
            var ext = DetectSupportedImageExtension(imgBytes);
            if (ext == null)
                throw new FormatException("صيغة الصورة غير مدعومة (يُسمح بـ JPG أو PNG أو WEBP فقط).");
            var fileName = $"mobile_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..5]}{ext}";
            savedImagePath = Path.Combine(BackupService.GetAttachmentsDirectory(), fileName);
            await File.WriteAllBytesAsync(savedImagePath, imgBytes);
        }

        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            var actor = string.IsNullOrWhiteSpace(sender) ? "جوال الكاشير" : sender.Trim();
            using var _auditActorScope = db.BeginAuditActorScope(actor);
            var activeCycleId = await db.TrainingCycles
                .Where(c => !c.IsClosed)
                .OrderByDescending(c => c.Id)
                .Select(c => (int?)c.Id)
                .FirstOrDefaultAsync();

            var item = new MobileInboxItem
            {
                ReceivedAt = DateTime.Now,
                CycleId = activeCycleId,
                SenderLabel = actor,
                SourceTypeHint = Enum.IsDefined(typeof(InvoiceSourceType), srcType) ? (InvoiceSourceType)srcType : InvoiceSourceType.Gameya,
                Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim(),
                ImagePath = savedImagePath,
                IsProcessed = false
            };

            db.MobileInboxItems.Add(item);
            await db.SaveChangesAsync();
            return item;
        }
        catch
        {
            if (!string.IsNullOrWhiteSpace(savedImagePath) && File.Exists(savedImagePath))
            {
                try { File.Delete(savedImagePath); } catch { }
            }
            throw;
        }
    }

    private static string? DetectSupportedImageExtension(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
            return ".jpg";
        if (bytes.Length >= 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
            return ".png";
        if (bytes.Length >= 12 &&
            bytes[0] == 'R' && bytes[1] == 'I' && bytes[2] == 'F' && bytes[3] == 'F' &&
            bytes[8] == 'W' && bytes[9] == 'E' && bytes[10] == 'B' && bytes[11] == 'P')
            return ".webp";
        return null;
    }

    private static byte[] BuildWsPongFrame(byte[] frameBytes, int bytesRead)
    {
        if (bytesRead < 2)
            return new byte[] { 0x8A, 0x00 };

        bool masked = (frameBytes[1] & 0x80) != 0;
        int len = frameBytes[1] & 0x7F;
        int offset = 2;
        if (len > 125 || bytesRead < offset + (masked ? 4 : 0))
            return new byte[] { 0x8A, 0x00 };

        int availablePayload = Math.Min(len, Math.Max(0, bytesRead - offset - (masked ? 4 : 0)));
        var pong = new byte[2 + availablePayload];
        pong[0] = 0x8A;
        pong[1] = (byte)availablePayload;
        if (availablePayload > 0)
        {
            if (masked)
            {
                for (int i = 0; i < availablePayload; i++)
                    pong[2 + i] = (byte)(frameBytes[offset + 4 + i] ^ frameBytes[offset + (i % 4)]);
            }
            else
            {
                Buffer.BlockCopy(frameBytes, offset, pong, 2, availablePayload);
            }
        }
        return pong;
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
        public string? QuerySearch { get; init; }
        public Dictionary<string, string> Headers { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public byte[] Body { get; init; } = Array.Empty<byte>();
    }

    private static async Task<SimpleHttpRequest?> ReadHttpRequestAsync(
        NetworkStream stream,
        int preAuthMaxBodyBytes,
        Func<string, Dictionary<string, string>, string?, bool> isAuthorizedForLargeBody,
        CancellationToken ct)
    {
        using var headerMs = new MemoryStream();
        var chunk = new byte[4096];
        int headerEndOffset = -1;
        int lastRead = 0;
        int match = 0;

        while (headerMs.Length < 16384)
        {
            int n = await stream.ReadAsync(chunk, 0, Math.Min(chunk.Length, 16384 - (int)headerMs.Length), ct);
            if (n <= 0) return null;
            lastRead = n;

            for (int i = 0; i < n; i++)
            {
                byte b = chunk[i];
                if ((match == 0 && b == '\r') ||
                    (match == 1 && b == '\n') ||
                    (match == 2 && b == '\r') ||
                    (match == 3 && b == '\n'))
                {
                    match++;
                    if (match == 4)
                    {
                        headerEndOffset = i + 1;
                        break;
                    }
                }
                else
                {
                    match = b == '\r' ? 1 : 0;
                }
            }

            if (headerEndOffset >= 0)
            {
                headerMs.Write(chunk, 0, headerEndOffset);
                break;
            }
            headerMs.Write(chunk, 0, n);
        }

        if (headerEndOffset < 0)
            return null;

        var headerText = Encoding.UTF8.GetString(headerMs.ToArray());
        var lines = headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0) return null;

        var firstParts = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (firstParts.Length < 3) throw new FormatException("Invalid HTTP request line");

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < lines.Length; i++)
        {
            var colon = lines[i].IndexOf(':');
            if (colon > 0)
                headers[lines[i][..colon].Trim()] = lines[i][(colon + 1)..].Trim();
        }

        var rawPath = firstParts[1];
        var qIdx = rawPath.IndexOf('?');
        var cleanPath = qIdx >= 0 ? rawPath[..qIdx] : rawPath;
        string? queryToken = null;
        string? querySearch = null;
        if (qIdx >= 0 && qIdx + 1 < rawPath.Length)
        {
            var query = rawPath[(qIdx + 1)..];
            foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = part.IndexOf('=');
                if (eq > 0)
                {
                    var key = part[..eq];
                    string val;
                    try
                    {
                        val = Uri.UnescapeDataString(part[(eq + 1)..]);
                    }
                    catch (UriFormatException ex)
                    {
                        throw new FormatException("Malformed URL query escape sequence", ex);
                    }
                    if (key.Equals("token", StringComparison.OrdinalIgnoreCase))
                        queryToken = val;
                    else if (key.Equals("q", StringComparison.OrdinalIgnoreCase))
                        querySearch = val;
                }
            }
        }

        byte[] body = Array.Empty<byte>();
        if (headers.TryGetValue("content-length", out var lenStr))
        {
            if (!long.TryParse(lenStr.Trim(), out var contentLenLong) || contentLenLong < 0)
                throw new FormatException("Invalid Content-Length");

            const long maxBody = 12 * 1024 * 1024;
            if (contentLenLong > maxBody)
                throw new InvalidOperationException("PayloadTooLarge");

            if (contentLenLong > preAuthMaxBodyBytes && !isAuthorizedForLargeBody(cleanPath, headers, queryToken))
                throw new UnauthorizedAccessException("Pre-auth large body rejected");

            int contentLen = (int)contentLenLong;
            if (contentLen > 0)
            {
                body = new byte[contentLen];
                int leftover = Math.Max(0, lastRead - headerEndOffset);
                int offset = Math.Min(leftover, contentLen);
                if (offset > 0)
                    Buffer.BlockCopy(chunk, headerEndOffset, body, 0, offset);

                while (offset < contentLen)
                {
                    int r = await stream.ReadAsync(body, offset, contentLen - offset, ct);
                    if (r <= 0) return null;
                    offset += r;
                }
            }
        }

        return new SimpleHttpRequest
        {
            Method = firstParts[0].ToUpperInvariant(),
            Path = cleanPath,
            QueryToken = queryToken,
            QuerySearch = querySearch,
            Headers = headers,
            Body = body
        };
    }

    private static async Task WriteHttpResponseAsync(NetworkStream stream, int statusCode, string contentType, byte[] body, string? allowedCorsOrigin = null)
    {
        var statusText = statusCode switch
        {
            200 => "OK",
            204 => "No Content",
            400 => "Bad Request",
            401 => "Unauthorized",
            409 => "Conflict",
            413 => "Payload Too Large",
            429 => "Too Many Requests",
            _ => "Not Found"
        };
        var corsLine = !string.IsNullOrEmpty(allowedCorsOrigin)
            ? $"Access-Control-Allow-Origin: {allowedCorsOrigin}\r\nVary: Origin\r\n"
            : string.Empty;
        var headers =
            $"HTTP/1.1 {statusCode} {statusText}\r\n" +
            $"Content-Type: {contentType}\r\n" +
            $"Content-Length: {body.Length}\r\n" +
            corsLine +
            "Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n" +
            "Access-Control-Allow-Headers: Content-Type, X-Hisba-Token\r\n" +
            "Connection: close\r\n\r\n";

        var hdrBytes = Encoding.ASCII.GetBytes(headers);
        await stream.WriteAsync(hdrBytes);
        if (body.Length > 0)
            await stream.WriteAsync(body);
        await stream.FlushAsync();
    }

    private static byte[] ReadEmbeddedPwaBytes(string fileName)
    {
        var asm = typeof(LocalSyncServerService).Assembly;
        var resName = $"BuffetManager.Core.Resources.HisbaPwa.{fileName}";
        using var s = asm.GetManifestResourceStream(resName)
            ?? throw new FileNotFoundException($"Embedded PWA asset missing: {resName}");
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    private static string GetMobileWebAppHtml(string sessionToken)
    {
        var template = Encoding.UTF8.GetString(ReadEmbeddedPwaBytes("index.html"));
        return template.Replace("__HISBA_SESSION_TOKEN__", JsonSerializer.Serialize(sessionToken), StringComparison.Ordinal);
    }

    public void Dispose()
    {
        Stop();
    }
}
