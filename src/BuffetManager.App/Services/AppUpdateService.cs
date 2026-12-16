using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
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
    string? InstallerDownloadUrl = null);

public class AppUpdateService
{
    public const string RepositoryUrl = "https://github.com/BADR-AM/hisba";
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/BADR-AM/hisba/releases/latest";
    public const string ReleasesPageUrl = "https://github.com/BADR-AM/hisba/releases";
    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromMinutes(5) };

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
            return v != null ? $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}" : "3.2.0";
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

    private static UpdateManager CreateManager() =>
        new(new GithubSource(RepositoryUrl, null, false));

    public async Task<UpdateCheckResult> CheckForUpdatesAsync()
    {
        var current = CurrentVersion;
        bool isVelopack = IsVelopackInstalled;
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

            var (hasSetup, latestTag, setupUrl) = await CheckGitHubLatestSetupReleaseAsync(current);
            if (!hasSetup)
            {
                return new UpdateCheckResult(
                    false,
                    false,
                    current,
                    latestTag ?? current,
                    $"أنت تستخدم أحدث إصدار من حِسبة (v{current}).");
            }

            var note = !string.IsNullOrWhiteSpace(setupUrl)
                ? $"يتوفر إصدار جديد v{latestTag} جاهز للتنزيل والتثبيت التلقائي في نفس مسار البرنامج."
                : $"يتوفر إصدار جديد v{latestTag} على GitHub — اضغط لفتح صفحة التحميل.";

            return new UpdateCheckResult(
                true,
                false,
                current,
                latestTag,
                note,
                null,
                setupUrl);
        }
        catch (Exception ex)
        {
            AppLogger.LogWarning("AppUpdateService.Check", ex.Message);
            return new UpdateCheckResult(
                false,
                isVelopack,
                current,
                null,
                $"تعذر فحص التحديثات حالياً: {ex.Message}");
        }
    }

    private static async Task<(bool IsNewer, string? LatestVersion, string? SetupUrl)> CheckGitHubLatestSetupReleaseAsync(string currentVersion)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApiUrl);
        req.Headers.UserAgent.ParseAdd("Hisba-Updater/3.2");
        req.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var resp = await SharedHttp.SendAsync(req);
        if (!resp.IsSuccessStatusCode)
            return (false, null, null);

        var json = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var tagRaw = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() : null;
        var latestVer = tagRaw?.Trim().TrimStart('v', 'V');
        if (string.IsNullOrWhiteSpace(latestVer))
            return (false, null, null);

        bool isNewer = Version.TryParse(latestVer, out var vLatest) &&
                       Version.TryParse(currentVersion, out var vCurr)
            ? vLatest > vCurr
            : !string.Equals(latestVer, currentVersion, StringComparison.OrdinalIgnoreCase);

        if (!isNewer)
            return (false, latestVer, null);

        string? setupUrl = null;
        if (root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assetsEl.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var nEl) ? nEl.GetString() : null;
                var dl = asset.TryGetProperty("browser_download_url", out var dEl) ? dEl.GetString() : null;
                if (!string.IsNullOrWhiteSpace(name) &&
                    name.StartsWith("Hisba-Setup-", StringComparison.OrdinalIgnoreCase) &&
                    name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(dl))
                {
                    setupUrl = dl;
                    break;
                }
            }
        }

        return (true, latestVer, setupUrl);
    }

    public async Task DownloadAndApplyUpdateAsync(
        UpdateInfo? updateInfo,
        string? installerDownloadUrl = null,
        Action<int>? onProgress = null,
        Action? onBeforeRestart = null)
    {
        if (updateInfo != null)
        {
            var mgr = CreateManager();
            if (mgr.IsInstalled)
            {
                await mgr.DownloadUpdatesAsync(updateInfo, progress => onProgress?.Invoke(progress));
                onBeforeRestart?.Invoke();
                mgr.ApplyUpdatesAndRestart(updateInfo);
                return;
            }
        }

        if (!string.IsNullOrWhiteSpace(installerDownloadUrl))
        {
            var tempInstaller = Path.Combine(
                Path.GetTempPath(),
                $"Hisba-Setup-Update-{DateTime.UtcNow:yyyyMMddHHmmss}.exe");

            using var req = new HttpRequestMessage(HttpMethod.Get, installerDownloadUrl);
            req.Headers.UserAgent.ParseAdd("Hisba-Updater/3.2");
            using var resp = await SharedHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
            resp.EnsureSuccessStatusCode();

            var totalBytes = resp.Content.Headers.ContentLength ?? -1L;
            await using (var src = await resp.Content.ReadAsStreamAsync())
            await using (var dst = new FileStream(tempInstaller, FileMode.Create, FileAccess.Write, FileShare.None, 65536, true))
            {
                var buffer = new byte[65536];
                long readTotal = 0;
                int lastPct = -1;
                int n;
                while ((n = await src.ReadAsync(buffer)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, n));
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

            onBeforeRestart?.Invoke();
            Process.Start(new ProcessStartInfo
            {
                FileName = tempInstaller,
                Arguments = "/SILENT /CLOSEAPPLICATIONS /RESTARTAPPLICATIONS /NORESTART",
                UseShellExecute = true
            });
            System.Windows.Application.Current?.Shutdown();
            return;
        }

        OpenReleasesPage();
    }

    public static void OpenReleasesPage()
    {
        Process.Start(new ProcessStartInfo(ReleasesPageUrl) { UseShellExecute = true });
    }
}
