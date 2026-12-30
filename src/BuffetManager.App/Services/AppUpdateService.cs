using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using BuffetManager.Core.Services;
using Velopack;
using Velopack.Sources;

namespace BuffetManager.App.Services;

public sealed record UpdateCheckResult(
    bool IsUpdateAvailable,
    bool IsVelopackManaged,
    string CurrentVersion,
    string? LatestVersion,
    string Message,
    UpdateInfo? PendingUpdate = null,
    string? InstallerDownloadUrl = null,
    string? ChecksumsDownloadUrl = null,
    bool IsPortableMode = false);

public class AppUpdateService
{
    public const string RepositoryUrl = "https://github.com/BADR-AM/hisba";
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/BADR-AM/hisba/releases/latest";
    public const string ReleasesPageUrl = "https://github.com/BADR-AM/hisba/releases";
    private static readonly HttpClient SharedHttp = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(10)
    })
    {
        Timeout = TimeSpan.FromMinutes(5)
    };

    public string CurrentVersion
    {
        get
        {
            try
            {
                var mgr = CreateManager();
                if (mgr.IsInstalled && mgr.CurrentVersion != null)
                    return mgr.CurrentVersion.ToString();
            }
            catch
            {
                // Fallback to assembly version
            }

            var v = Assembly.GetExecutingAssembly().GetName().Version;
            return v != null ? $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}" : "4.4.1";
        }
    }

    public bool IsVelopackInstalled
    {
        get
        {
            try
            {
                return CreateManager().IsInstalled;
            }
            catch
            {
                return false;
            }
        }
    }

    public bool IsPortableInstallation
    {
        get
        {
            if (IsVelopackInstalled) return false;
            try
            {
                return !File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe"));
            }
            catch
            {
                return false;
            }
        }
    }

    private static UpdateManager CreateManager() =>
        new(new GithubSource(RepositoryUrl, null, false));

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        var current = CurrentVersion;
        bool isVelopack = IsVelopackInstalled;
        bool isPortable = IsPortableInstallation;
        try
        {
            if (isVelopack)
            {
                var mgr = CreateManager();
                var info = await mgr.CheckForUpdatesAsync();
                if (info == null)
                {
                    return new UpdateCheckResult(
                        false,
                        true,
                        current,
                        current,
                        $"أنت تستخدم أحدث إصدار من حِسبة (v{current}).");
                }

                var targetVer = info.TargetFullRelease.Version.ToString();
                return new UpdateCheckResult(
                    true,
                    true,
                    current,
                    targetVer,
                    $"يتوفر إصدار جديد v{targetVer} جاهز للتنزيل والتحديث التلقائي.",
                    info);
            }

            var (hasSetup, latestTag, setupUrl, checksumUrl) = await CheckGitHubLatestSetupReleaseAsync(current, ct);
            if (!hasSetup)
            {
                return new UpdateCheckResult(
                    false,
                    false,
                    current,
                    latestTag ?? current,
                    $"أنت تستخدم أحدث إصدار من حِسبة (v{current}).",
                    IsPortableMode: isPortable);
            }

            string note;
            if (isPortable)
            {
                note = $"يتوفر إصدار جديد v{latestTag} — أنت تعمل من النسخة المحمولة (Portable)؛ افتح صفحة الإصدارات لتحميل الأرشيف المحدث.";
            }
            else if (!string.IsNullOrWhiteSpace(setupUrl))
            {
                note = $"يتوفر إصدار جديد v{latestTag} جاهز للتنزيل والتثبيت التلقائي في نفس مسار البرنامج.";
            }
            else
            {
                note = $"يتوفر إصدار جديد v{latestTag} على GitHub — اضغط لفتح صفحة التحميل.";
            }

            return new UpdateCheckResult(
                true,
                false,
                current,
                latestTag,
                note,
                null,
                isPortable ? null : setupUrl,
                isPortable ? null : checksumUrl,
                isPortable);
        }
        catch (Exception ex)
        {
            AppLogger.LogWarning("AppUpdateService.Check", ex.Message);
            return new UpdateCheckResult(
                false,
                isVelopack,
                current,
                null,
                $"تعذر فحص التحديثات حالياً: {ex.Message}",
                IsPortableMode: isPortable);
        }
    }

    private static async Task<(bool IsNewer, string? LatestVersion, string? SetupUrl, string? ChecksumsUrl)> CheckGitHubLatestSetupReleaseAsync(
        string currentVersion,
        CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApiUrl);
        req.Headers.UserAgent.ParseAdd("Hisba-Updater/4.4.1");
        req.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var resp = await SharedHttp.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode)
            return (false, null, null, null);

        var json = await resp.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var tagRaw = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() : null;
        var latestVer = tagRaw?.Trim().TrimStart('v', 'V');
        if (string.IsNullOrWhiteSpace(latestVer))
            return (false, null, null, null);

        bool isNewer = Version.TryParse(latestVer, out var vLatest) &&
                       Version.TryParse(currentVersion, out var vCurr)
            ? vLatest > vCurr
            : !string.Equals(latestVer, currentVersion, StringComparison.OrdinalIgnoreCase);

        if (!isNewer)
            return (false, latestVer, null, null);

        string? setupUrl = null;
        string? checksumsUrl = null;
        if (root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assetsEl.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var nEl) ? nEl.GetString() : null;
                var dl = asset.TryGetProperty("browser_download_url", out var dEl) ? dEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(dl))
                    continue;

                if (name.StartsWith("Hisba-Setup-", StringComparison.OrdinalIgnoreCase) &&
                    name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    setupUrl = dl;
                }
                else if (string.Equals(name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                {
                    checksumsUrl = dl;
                }
            }
        }

        return (true, latestVer, setupUrl, checksumsUrl);
    }

    public async Task DownloadAndApplyUpdateAsync(
        UpdateInfo? updateInfo,
        string? installerDownloadUrl = null,
        Action<int>? onProgress = null,
        Action? onBeforeRestart = null,
        string? checksumsDownloadUrl = null,
        CancellationToken ct = default)
    {
        if (updateInfo != null)
        {
            var mgr = CreateManager();
            if (mgr.IsInstalled)
            {
                await mgr.DownloadUpdatesAsync(updateInfo, progress => onProgress?.Invoke(progress));
                onBeforeRestart?.Invoke();
                App.PrepareForUpdateRestart();
                mgr.ApplyUpdatesAndRestart(updateInfo);
                return;
            }
        }

        if (IsPortableInstallation)
        {
            OpenReleasesPage();
            return;
        }

        if (!string.IsNullOrWhiteSpace(installerDownloadUrl))
        {
            if (string.IsNullOrWhiteSpace(checksumsDownloadUrl))
                throw new InvalidOperationException("ملف التحقق SHA256SUMS.txt غير متوفر لهذا الإصدار؛ يُرجى التحقق والتنزيل يدوياً من صفحة الإصدارات.");

            var fileName = Path.GetFileName(new Uri(installerDownloadUrl).LocalPath);
            var tempInstaller = Path.Combine(
                Path.GetTempPath(),
                $"Hisba-Setup-Update-{DateTime.UtcNow:yyyyMMddHHmmss}.exe");

            bool startedInstaller = false;
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, installerDownloadUrl);
                req.Headers.UserAgent.ParseAdd("Hisba-Updater/4.4.1");
                using var resp = await SharedHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                resp.EnsureSuccessStatusCode();

                var totalBytes = resp.Content.Headers.ContentLength ?? -1L;
                await using (var src = await resp.Content.ReadAsStreamAsync(ct))
                await using (var dst = new FileStream(tempInstaller, FileMode.Create, FileAccess.Write, FileShare.None, 65536, true))
                {
                    var buffer = new byte[65536];
                    long readTotal = 0;
                    int lastPct = -1;
                    int n;
                    while ((n = await src.ReadAsync(buffer, ct)) > 0)
                    {
                        await dst.WriteAsync(buffer.AsMemory(0, n), ct);
                        readTotal += n;
                        if (totalBytes > 0)
                        {
                            var pct = (int)Math.Clamp((readTotal * 100L) / totalBytes, 0, 100);
                            if (pct != lastPct)
                            {
                                lastPct = pct;
                                onProgress?.Invoke(pct);
                            }
                        }
                    }
                }

                await VerifySha256ChecksumAsync(tempInstaller, fileName, checksumsDownloadUrl, ct);

                onBeforeRestart?.Invoke();
                App.PrepareForUpdateRestart();
                Process.Start(new ProcessStartInfo
                {
                    FileName = tempInstaller,
                    Arguments = "/SILENT /CLOSEAPPLICATIONS /RESTARTAPPLICATIONS /NORESTART",
                    UseShellExecute = true
                });
                startedInstaller = true;
                System.Windows.Application.Current?.Shutdown();
                return;
            }
            finally
            {
                if (!startedInstaller)
                {
                    try
                    {
                        if (File.Exists(tempInstaller))
                            File.Delete(tempInstaller);
                    }
                    catch { }
                }
            }
        }

        OpenReleasesPage();
    }

    private static async Task VerifySha256ChecksumAsync(
        string downloadedFilePath,
        string expectedFileName,
        string checksumsUrl,
        CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, checksumsUrl);
        req.Headers.UserAgent.ParseAdd("Hisba-Updater/4.4.1");
        using var resp = await SharedHttp.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        var body = await resp.Content.ReadAsStringAsync(ct);

        string? expectedHash = null;
        foreach (var rawLine in body.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = rawLine.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
            {
                var namePart = Path.GetFileName(parts[^1].TrimStart('*'));
                if (string.Equals(namePart, expectedFileName, StringComparison.OrdinalIgnoreCase))
                {
                    expectedHash = parts[0].Trim();
                    break;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(expectedHash))
            throw new InvalidDataException($"ملف SHA256SUMS.txt لا يحتوي على بصمة للملف {expectedFileName}.");

        await using var fs = File.OpenRead(downloadedFilePath);
        var actualBytes = await SHA256.HashDataAsync(fs, ct);
        var actualHex = Convert.ToHexString(actualBytes);
        if (!string.Equals(actualHex, expectedHash, StringComparison.OrdinalIgnoreCase))
        {
            fs.Close();
            try { File.Delete(downloadedFilePath); } catch { }
            throw new InvalidDataException("فشل التحقق الأمني من سلامة ملف التحديث (SHA-256 mismatch).");
        }
    }

    public static void OpenReleasesPage()
    {
        Process.Start(new ProcessStartInfo(ReleasesPageUrl) { UseShellExecute = true });
    }
}
