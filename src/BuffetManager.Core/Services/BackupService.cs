using Microsoft.Data.Sqlite;

namespace BuffetManager.Core.Services;

public static class BackupService
{
    public static string GetDefaultDataDirectory()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var dir = Path.Combine(appData, "BuffetManager");
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static string GetDatabasePath()
    {
        return Path.Combine(GetDefaultDataDirectory(), "buffet_manager.db");
    }

    public static string GetDefaultBackupDirectory()
    {
        var dir = Path.Combine(GetDefaultDataDirectory(), "Backups");
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static string GetAttachmentsDirectory()
    {
        var dir = Path.Combine(GetDefaultDataDirectory(), "Attachments");
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static string GetScanQueueDirectory()
    {
        var dir = Path.Combine(GetDefaultDataDirectory(), "ScanQueue");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static readonly HashSet<string> AllowedAttachmentExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".webp", ".bmp", ".pdf"
    };

    private static string SanitizeMediaExtension(string sourceFilePath)
    {
        var ext = Path.GetExtension(sourceFilePath);
        return AllowedAttachmentExtensions.Contains(ext) ? ext.ToLowerInvariant() : ".jpg";
    }

    public static string SaveAttachmentCopy(string sourceFilePath)
    {
        if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
            throw new FileNotFoundException("ملف الفاتورة المحدد غير موجود.", sourceFilePath);

        var ext = SanitizeMediaExtension(sourceFilePath);
        var fileName = $"inv_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}{ext}";
        var destPath = Path.Combine(GetAttachmentsDirectory(), fileName);
        if (!string.Equals(Path.GetFullPath(sourceFilePath), Path.GetFullPath(destPath), StringComparison.OrdinalIgnoreCase))
            File.Copy(sourceFilePath, destPath, overwrite: true);
        return destPath;
    }

    public static string SaveScanQueueCopy(string sourceFilePath)
    {
        if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
            throw new FileNotFoundException("ملف المسح المحدد غير موجود.", sourceFilePath);

        var ext = SanitizeMediaExtension(sourceFilePath);
        var fileName = $"scan_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}{ext}";
        var destPath = Path.Combine(GetScanQueueDirectory(), fileName);
        if (!string.Equals(Path.GetFullPath(sourceFilePath), Path.GetFullPath(destPath), StringComparison.OrdinalIgnoreCase))
            File.Copy(sourceFilePath, destPath, overwrite: true);
        return destPath;
    }

    public static string CreateBackup(
        string dbPath,
        string? targetFolder = null,
        string? secondaryFolder = null,
        int retentionCount = 14)
    {
        var folder = string.IsNullOrWhiteSpace(targetFolder) ? GetDefaultBackupDirectory() : targetFolder;
        Directory.CreateDirectory(folder);

        var fileName = $"BuffetBackup_{DateTime.Now:yyyyMMdd_HHmmss_fff}.db";
        var backupFile = Path.Combine(folder, fileName);

        var srcConnStr = new SqliteConnectionStringBuilder { DataSource = dbPath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString();
        var dstConnStr = new SqliteConnectionStringBuilder { DataSource = backupFile, Pooling = false }.ToString();
        using (var sourceConn = new SqliteConnection(srcConnStr))
        using (var destConn = new SqliteConnection(dstConnStr))
        {
            sourceConn.Open();
            destConn.Open();
            sourceConn.BackupDatabase(destConn);
        }

        if (retentionCount > 0)
            PruneOldBackups(folder, retentionCount);

        if (!string.IsNullOrWhiteSpace(secondaryFolder) &&
            !string.Equals(Path.GetFullPath(secondaryFolder), Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                Directory.CreateDirectory(secondaryFolder);
                var secondaryFile = Path.Combine(secondaryFolder, fileName);
                File.Copy(backupFile, secondaryFile, overwrite: true);
                if (retentionCount > 0)
                    PruneOldBackups(secondaryFolder, retentionCount);
            }
            catch (Exception ex)
            {
                AppLogger.LogWarning("BackupService.SecondaryBackup", "Secondary backup copy failed", ex);
            }
        }

        return backupFile;
    }

    public static int PruneOldBackups(string folder, int keepCount = 14)
    {
        if (!Directory.Exists(folder) || keepCount <= 0)
            return 0;

        var files = new DirectoryInfo(folder)
            .GetFiles("BuffetBackup_*.db")
            .OrderByDescending(f => f.CreationTimeUtc)
            .ThenByDescending(f => f.Name, StringComparer.Ordinal)
            .ToList();

        int deleted = 0;
        foreach (var old in files.Skip(keepCount))
        {
            try
            {
                old.Delete();
                deleted++;
            }
            catch (Exception ex)
            {
                AppLogger.LogWarning("BackupService.PruneOldBackups", "Could not delete old backup file", ex);
            }
        }
        return deleted;
    }

    public static void RestoreBackup(string backupFilePath, string dbPath)
    {
        if (!File.Exists(backupFilePath))
            throw new FileNotFoundException("ملف النسخة الاحتياطية غير موجود.", backupFilePath);

        if (new FileInfo(backupFilePath).Length < 4096)
            throw new InvalidOperationException("ملف النسخة الاحتياطية تالف أو غير صالح.");

        // Validate SQLite integrity and required schema before overwriting the live DB
        var checkConnStr = new SqliteConnectionStringBuilder { DataSource = backupFilePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString();
        using (var checkConn = new SqliteConnection(checkConnStr))
        {
            checkConn.Open();
            using (var integrityCmd = checkConn.CreateCommand())
            {
                integrityCmd.CommandText = "PRAGMA integrity_check;";
                var integrityResult = Convert.ToString(integrityCmd.ExecuteScalar())?.Trim();
                if (!string.Equals(integrityResult, "ok", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"ملف النسخة الاحتياطية فشل في فحص السلامة (integrity_check: {integrityResult}).");
            }
            using var checkCmd = checkConn.CreateCommand();
            checkCmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name IN ('TrainingCycles','AppSettings');";
            var tablesFound = Convert.ToInt32(checkCmd.ExecuteScalar());
            if (tablesFound < 2)
                throw new InvalidOperationException("الملف المحدد لا يطابق قاعدة بيانات صالحة لنظام حِسبة.");
        }

        // Create pre-restore safety snapshot when live DB exists
        if (File.Exists(dbPath) && new FileInfo(dbPath).Length > 0)
        {
            try
            {
                CreateBackup(dbPath, targetFolder: Path.Combine(GetDefaultBackupDirectory(), "PreRestore"));
            }
            catch (Exception ex)
            {
                AppLogger.LogWarning("BackupService.RestoreBackup", "Pre-restore safety backup failed", ex);
            }
        }

        SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "-wal", "-shm" })
        {
            var sidecar = dbPath + suffix;
            if (File.Exists(sidecar))
            {
                try { File.Delete(sidecar); }
                catch (Exception ex)
                {
                    AppLogger.LogWarning("BackupService.RestoreBackup", $"Could not delete sidecar file {sidecar}", ex);
                }
            }
        }

        var restoreSrcStr = new SqliteConnectionStringBuilder { DataSource = backupFilePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString();
        var restoreDstStr = new SqliteConnectionStringBuilder { DataSource = dbPath, Pooling = false }.ToString();
        using var sourceConn = new SqliteConnection(restoreSrcStr);
        using var destConn = new SqliteConnection(restoreDstStr);
        sourceConn.Open();
        destConn.Open();
        sourceConn.BackupDatabase(destConn);
    }
}
