using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using BuffetManager.Core.Services;

namespace BuffetManager.App.Services;

public static class FirewallHelper
{
    public static string GetPortRuleName(int port) => $"Hisba Local Sync Port {port}";
    public const string AppRuleName = "Hisba Local Sync";

    public static async Task<bool> IsPortAllowedAsync(int port, CancellationToken ct = default)
    {
        try
        {
            if (await QueryRuleExistsAsync(GetPortRuleName(port), ct).ConfigureAwait(false))
                return true;
            if (await QueryRuleExistsAsync(AppRuleName, ct).ConfigureAwait(false))
                return true;
            return false;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<bool> QueryRuleExistsAsync(string ruleName, CancellationToken ct)
    {
        using var proc = Process.Start(new ProcessStartInfo
        {
            FileName = "netsh",
            Arguments = $"advfirewall firewall show rule name=\"{ruleName}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        });
        if (proc == null) return false;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            var outputTask = proc.StandardOutput.ReadToEndAsync(cts.Token);
            await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            var output = await outputTask.ConfigureAwait(false);
            return proc.ExitCode == 0 && output.Contains(ruleName, StringComparison.OrdinalIgnoreCase);
        }
        catch (OperationCanceledException)
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            return false;
        }
    }

    public static async Task<(bool Success, string ErrorMessage)> TryOpenFirewallWithElevationAsync(
        int port,
        CancellationToken ct = default)
    {
        try
        {
            var ruleName = GetPortRuleName(port);
            var exePath = Environment.ProcessPath;
            var appRuleCmd = !string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath)
                ? $"netsh advfirewall firewall delete rule name=\"{AppRuleName}\" >nul 2>&1 & " +
                  $"netsh advfirewall firewall add rule name=\"{AppRuleName}\" dir=in action=allow program=\"{exePath}\" enable=yes profile=any & "
                : string.Empty;

            var cmdArgs =
                $"/c {appRuleCmd}" +
                $"netsh advfirewall firewall delete rule name=\"{ruleName}\" >nul 2>&1 & " +
                $"netsh advfirewall firewall add rule name=\"{ruleName}\" dir=in action=allow protocol=TCP localport={port} enable=yes profile=any";

            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = cmdArgs,
                Verb = "runas",
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden
            });
            if (proc == null)
                return (false, "تعذر تشغيل أداة الجدار الناري.");

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(25));
            await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            if (proc.ExitCode != 0)
                return (false, $"لم يتم حفظ قاعدة الجدار الناري (ExitCode={proc.ExitCode}).");

            return (true, string.Empty);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (false, "تم إلغاء طلب صلاحية المسؤول (UAC).");
        }
        catch (OperationCanceledException)
        {
            return (false, "انتهت مهلة انتظار أداة الجدار الناري.");
        }
        catch (Exception ex)
        {
            AppLogger.LogWarning("FirewallHelper.Open", ex.Message);
            return (false, ex.Message);
        }
    }

    public static async Task<bool> IsPublicNetworkProfileActiveAsync(CancellationToken ct = default)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "netsh",
                Arguments = "advfirewall monitor show currentprofile",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            if (proc == null) return false;

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(3));
            var outputTask = proc.StandardOutput.ReadToEndAsync(cts.Token);
            await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            var output = await outputTask.ConfigureAwait(false);
            return output.Contains("Public Profile", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}
