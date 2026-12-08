using System.Diagnostics;
using System.Reflection;
using Velopack;
using Velopack.Sources;

namespace BuffetManager.App.Services;

public sealed record UpdateCheckResult(
    bool IsUpdateAvailable,
    bool IsVelopackManaged,
    string CurrentVersion,
    string? LatestVersion,
    string Message,
    UpdateInfo? PendingUpdate = null);

public class AppUpdateService
{
    public const string RepositoryUrl = "https://github.com/BADR-AM/hisba";
    public const string ReleasesPageUrl = "https://github.com/BADR-AM/hisba/releases";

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
            return v != null ? $"{v.Major}.{v.Minor}.{v.Build}" : "2.0.0";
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
        try
        {
            var mgr = CreateManager();
            var info = await mgr.CheckForUpdatesAsync();
            if (info == null)
            {
                return new UpdateCheckResult(
                    false,
                    mgr.IsInstalled,
                    current,
                    current,
                    $"أنت تستخدم أحدث إصدار من حِسبة (v{current}).");
            }

            var targetVer = info.TargetFullRelease.Version.ToString();
            var note = mgr.IsInstalled
                ? $"يتوفر إصدار جديد v{targetVer} جاهز للتنزيل والتحديث التلقائي."
                : $"يتوفر إصدار جديد v{targetVer} على GitHub (النسخة الحالية تعمل في الوضع المحمول/التطويري — يمكنك تنزيل المثبت من صفحة الإصدارات).";

            return new UpdateCheckResult(
                true,
                mgr.IsInstalled,
                current,
                targetVer,
                note,
                mgr.IsInstalled ? info : null);
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(
                false,
                IsVelopackInstalled,
                current,
                null,
                $"تعذر فحص التحديثات حالياً: {ex.Message}");
        }
    }

    public async Task DownloadAndApplyUpdateAsync(UpdateInfo updateInfo, Action<int>? onProgress = null)
    {
        var mgr = CreateManager();
        if (!mgr.IsInstalled)
        {
            OpenReleasesPage();
            return;
        }

        await mgr.DownloadUpdatesAsync(updateInfo, progress => onProgress?.Invoke(progress));
        mgr.ApplyUpdatesAndRestart(updateInfo);
    }

    public static void OpenReleasesPage()
    {
        Process.Start(new ProcessStartInfo(ReleasesPageUrl) { UseShellExecute = true });
    }
}
