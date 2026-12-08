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

    public static string SaveAttachmentCopy(string sourceFilePath)
    {
        var ext = Path.GetExtension(sourceFilePath);
        var fileName = $"inv_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}{ext}";
        var destPath = Path.Combine(GetAttachmentsDirectory(), fileName);
        File.Copy(sourceFilePath, destPath, overwrite: true);
        return destPath;
    }

    public static string CreateBackup(string dbPath, string? targetFolder = null)
    {
        var folder = string.IsNullOrWhiteSpace(targetFolder) ? GetDefaultBackupDirectory() : targetFolder;
        Directory.CreateDirectory(folder);

        var backupFile = Path.Combine(folder, $"BuffetBackup_{DateTime.Now:yyyyMMdd_HHmmss}.db");

        using var sourceConn = new SqliteConnection($"Data Source={dbPath}");
        using var destConn = new SqliteConnection($"Data Source={backupFile}");
        sourceConn.Open();
        destConn.Open();
        sourceConn.BackupDatabase(destConn);

        return backupFile;
    }

    public static void RestoreBackup(string backupFilePath, string dbPath)
    {
        if (!File.Exists(backupFilePath))
            throw new FileNotFoundException("ملف النسخة الاحتياطية غير موجود.", backupFilePath);

        SqliteConnection.ClearAllPools();

        using var sourceConn = new SqliteConnection($"Data Source={backupFilePath}");
        using var destConn = new SqliteConnection($"Data Source={dbPath}");
        sourceConn.Open();
        destConn.Open();
        sourceConn.BackupDatabase(destConn);
    }
}
