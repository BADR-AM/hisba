using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using BuffetManager.Core.Services;

namespace BuffetManager.App.Services;

public static class FirewallHelper
{
    public static string GetPortRuleName(int port) => $"Hisba Local Sync Port {port}";
    public const string AppRuleName = "Hisba Local Sync";

    public static bool IsPortAllowed(int port)
    {
        try
        {
            if (QueryRuleExists(GetPortRuleName(port)))
                return true;
            if (QueryRuleExists(AppRuleName))
                return true;
            return false;
        }
        catch
        {
            return false;
        }
    }

    private static bool QueryRuleExists(string ruleName)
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
        var output = proc.StandardOutput.ReadToEnd();
        proc.WaitForExit(3000);
        return proc.ExitCode == 0 && output.Contains(ruleName, StringComparison.OrdinalIgnoreCase);
    }

    public static bool TryOpenFirewallWithElevation(int port, out string errorMessage)
    {
        errorMessage = string.Empty;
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
            {
                errorMessage = "تعذر تشغيل أداة الجدار الناري.";
                return false;
            }
            proc.WaitForExit(15000);
            if (proc.ExitCode != 0)
            {
                errorMessage = $"لم يتم حفظ قاعدة الجدار الناري (ExitCode={proc.ExitCode}).";
                return false;
            }
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            errorMessage = "تم إلغاء طلب صلاحية المسؤول (UAC).";
            return false;
        }
        catch (Exception ex)
        {
            AppLogger.LogWarning("FirewallHelper.Open", ex.Message);
            errorMessage = ex.Message;
            return false;
        }
    }
}
