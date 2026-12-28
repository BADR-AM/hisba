using System.Security.Cryptography;
using System.Text;

namespace BuffetManager.Core.Services;

/// <summary>
/// تشفير وفك تشفير الإعدادات الحساسة ومفاتيح API محلياً عبر Windows DPAPI
/// </summary>
public static class SecretProtectionService
{
    private const string Prefix = "dpapi:v1:";
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Hisba.BuffetManager.SecretScope.v1");

    public static bool IsProtected(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.StartsWith(Prefix, StringComparison.Ordinal);

    public static string? Protect(string? plaintext)
    {
        if (string.IsNullOrWhiteSpace(plaintext))
            return null;

        var trimmed = plaintext.Trim();
        if (IsProtected(trimmed))
            return trimmed;

        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Windows DPAPI is only supported on Windows.");

        var rawBytes = Encoding.UTF8.GetBytes(trimmed);
        var protectedBytes = ProtectedData.Protect(rawBytes, Entropy, DataProtectionScope.CurrentUser);
        return Prefix + Convert.ToBase64String(protectedBytes);
    }

    public static string? Unprotect(string? storedValue)
    {
        TryUnprotect(storedValue, out var plaintext, out _);
        return plaintext;
    }

    public static bool TryUnprotect(string? storedValue, out string? plaintext, out bool failedDifferentUserOrCorrupt)
    {
        plaintext = null;
        failedDifferentUserOrCorrupt = false;

        if (string.IsNullOrWhiteSpace(storedValue))
            return true;

        var trimmed = storedValue.Trim();
        if (!IsProtected(trimmed))
        {
            plaintext = trimmed; // Legacy plaintext fallback before silent migration
            return true;
        }

        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Windows DPAPI is only supported on Windows.");

        try
        {
            var payload = Convert.FromBase64String(trimmed[Prefix.Length..]);
            var rawBytes = ProtectedData.Unprotect(payload, Entropy, DataProtectionScope.CurrentUser);
            plaintext = Encoding.UTF8.GetString(rawBytes);
            return true;
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            failedDifferentUserOrCorrupt = true;
            AppLogger.LogWarning("SecretProtectionService.Unprotect", "تعذر فك تشفير المفتاح المحفوظ (ربما من جهاز أو حساب مستخدم آخر).", ex);
            return false;
        }
    }
}
