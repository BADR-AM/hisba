namespace BuffetManager.Core.Services;

/// <summary>
/// مسجّل تشخيصي خفيف وآمن للخيوط يكتب الأخطاء والأحداث المهمة في مجلد بيانات التطبيق دون تعطيل التشغيل.
/// </summary>
public static class AppLogger
{
    private static readonly object SyncRoot = new();
    private const long MaxLogBytes = 2 * 1024 * 1024;

    public static string LogFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "BuffetManager",
        "app.log");

    public static string GetLogFilePath() => LogFilePath;

    public static void LogInfo(string context, string message) =>
        WriteEntry("INFO", context, message, null);

    public static void LogWarning(string context, string message, Exception? ex = null) =>
        WriteEntry("WARN", context, message, ex);

    public static void LogError(string context, Exception ex, string? extraMessage = null) =>
        WriteEntry("ERROR", context, string.IsNullOrWhiteSpace(extraMessage) ? ex.Message : $"{extraMessage} | {ex.Message}", ex);

    public static void LogError(string context, string message, Exception? ex = null) =>
        WriteEntry("ERROR", context, ex == null ? message : $"{message} | {ex.Message}", ex);

    private static void WriteEntry(string level, string context, string message, Exception? ex)
    {
        try
        {
            var path = LogFilePath;
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            lock (SyncRoot)
            {
                if (File.Exists(path) && new FileInfo(path).Length > MaxLogBytes)
                {
                    var archivePath = path + ".prev";
                    File.Copy(path, archivePath, overwrite: true);
                    File.WriteAllText(path, string.Empty);
                }

                var sb = new System.Text.StringBuilder();
                sb.Append('[').Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff")).Append("] ")
                  .Append('[').Append(level).Append("] ")
                  .Append('[').Append(context).Append("] ")
                  .AppendLine(message);

                if (ex != null)
                    sb.AppendLine(ex.ToString());

                File.AppendAllText(path, sb.ToString());
            }
        }
        catch
        {
            // Logging itself must never crash the host process
        }
    }
}
