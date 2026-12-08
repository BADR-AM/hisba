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

    public static string SaveAttachmentCopy(string sourceFilePath)
    {
        var ext = Path.GetExtension(sourceFilePath);
        if (string.IsNullOrWhiteSpace(ext)) ext = ".jpg";
        var fileName = $"inv_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}{ext}";
        var destPath = Path.Combine(GetAttachmentsDirectory(), fileName);
        if (!string.Equals(Path.GetFullPath(sourceFilePath), Path.GetFullPath(destPath), StringComparison.OrdinalIgnoreCase))
            File.Copy(sourceFilePath, destPath, overwrite: true);
        return destPath;
    }

    public static string SaveScanQueueCopy(string sourceFilePath)
    {
        var ext = Path.GetExtension(sourceFilePath);
        if (string.IsNullOrWhiteSpace(ext)) ext = ".jpg";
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

        using (var sourceConn = new SqliteConnection($"Data Source={dbPath};Pooling=False"))
        using (var destConn = new SqliteConnection($"Data Source={backupFile};Pooling=False"))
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
            catch
            {
                // Secondary path (e.g. disconnected USB) should not fail primary backup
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
            catch
            {
                // Ignore locked files
            }
        }
        return deleted;
    }

    public static void RestoreBackup(string backupFilePath, string dbPath)
    {
        if (!File.Exists(backupFilePath))
            throw new FileNotFoundException("ملف النسخة الاحتياطية غير موجود.", backupFilePath);

        SqliteConnection.ClearAllPools();

        using var sourceConn = new SqliteConnection($"Data Source={backupFilePath};Pooling=False");
        using var destConn = new SqliteConnection($"Data Source={dbPath};Pooling=False");
        sourceConn.Open();
        destConn.Open();
        sourceConn.BackupDatabase(destConn);
    }
}
