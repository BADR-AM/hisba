using System.IO.Compression;
using System.Text;
using System.Text.Json;
using BuffetManager.Core.Data;
using BuffetManager.Core.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace BuffetManager.Core.Services;

public sealed record BackupExecutionResult(
    string PrimaryBackupPath,
    bool SecondaryAttempted,
    bool SecondarySucceeded,
    string? SecondaryErrorMessage);

public sealed record RestoreExecutionResult(
    string? PreRestoreBackupPath,
    int RestoredAttachmentCount,
    bool NeedsApiKeyReentry);

public sealed record StorageFootprintInfo(
    long DatabaseBytes,
    long WalBytes,
    long AttachmentsBytes,
    int AttachmentsCount,
    long ScanQueueBytes,
    long BackupsBytes)
{
    public long TotalBytes => DatabaseBytes + WalBytes + AttachmentsBytes + ScanQueueBytes + BackupsBytes;
}

public sealed record AttachmentCleanupResult(
    int OrphansDeleted,
    int AgedArchivedDeleted,
    long BytesFreed,
    string? ArchiveZipPath);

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
        int retentionCount = 14) =>
        CreateBackupDetailed(dbPath, targetFolder, secondaryFolder, retentionCount).PrimaryBackupPath;

    public static void ApplyBackupOutcome(AppSettings settings, BackupExecutionResult result)
    {
        settings.LastBackupAt = DateTime.Now;
        if (result.SecondaryAttempted)
        {
            settings.LastSecondaryBackupAt = DateTime.Now;
            settings.LastSecondaryBackupOk = result.SecondarySucceeded;
            settings.LastSecondaryBackupError = result.SecondarySucceeded
                ? null
                : (result.SecondaryErrorMessage?.Length > 380
                    ? result.SecondaryErrorMessage[..380]
                    : result.SecondaryErrorMessage);
        }
        else if (string.IsNullOrWhiteSpace(settings.SecondaryBackupFolderPath))
        {
            settings.LastSecondaryBackupOk = null;
            settings.LastSecondaryBackupError = null;
        }
    }

    public static void TryCheckpointWal(string dbPath)
    {
        if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath))
            return;

        try
        {
            var connStr = new SqliteConnectionStringBuilder
            {
                DataSource = dbPath,
                Pooling = false,
                DefaultTimeout = 2
            }.ToString();
            using var conn = new SqliteConnection(connStr);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA busy_timeout=1500; PRAGMA wal_checkpoint(TRUNCATE);";
            cmd.ExecuteNonQuery();
        }
        catch (Exception ex)
        {
            AppLogger.LogWarning("BackupService.TryCheckpointWal", "WAL checkpoint skipped/deferred", ex);
        }
    }

    public static BackupExecutionResult CreateBackupDetailed(
        string dbPath,
        string? targetFolder = null,
        string? secondaryFolder = null,
        int retentionCount = 14)
    {
        var folder = string.IsNullOrWhiteSpace(targetFolder) ? GetDefaultBackupDirectory() : targetFolder;
        Directory.CreateDirectory(folder);

        TryCheckpointWal(dbPath);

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

        bool secondaryAttempted = false;
        bool secondarySucceeded = false;
        string? secondaryError = null;

        if (!string.IsNullOrWhiteSpace(secondaryFolder) &&
            !string.Equals(Path.GetFullPath(secondaryFolder), Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase))
        {
            secondaryAttempted = true;
            try
            {
                Directory.CreateDirectory(secondaryFolder);
                var secondaryFile = Path.Combine(secondaryFolder, fileName);
                File.Copy(backupFile, secondaryFile, overwrite: true);
                if (retentionCount > 0)
                    PruneOldBackups(secondaryFolder, retentionCount);
                secondarySucceeded = true;
            }
            catch (Exception ex)
            {
                secondaryError = ex.Message;
                AppLogger.LogWarning("BackupService.SecondaryBackup", "Secondary backup copy failed", ex);
            }
        }

        return new BackupExecutionResult(backupFile, secondaryAttempted, secondarySucceeded, secondaryError);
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
        RestoreDatabaseFileOnly(backupFilePath, dbPath);
    }

    public static void ValidateSqliteBackup(string backupFilePath)
    {
        if (!File.Exists(backupFilePath))
            throw new FileNotFoundException("ملف النسخة الاحتياطية غير موجود.", backupFilePath);

        if (new FileInfo(backupFilePath).Length < 4096)
            throw new InvalidOperationException("ملف النسخة الاحتياطية تالف أو غير صالح.");

        var checkConnStr = new SqliteConnectionStringBuilder { DataSource = backupFilePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString();
        using var checkConn = new SqliteConnection(checkConnStr);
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

    private static string? RestoreDatabaseFileOnly(string backupFilePath, string dbPath)
    {
        ValidateSqliteBackup(backupFilePath);

        string? preRestorePath = null;
        if (File.Exists(dbPath) && new FileInfo(dbPath).Length > 0)
        {
            try
            {
                preRestorePath = CreateBackup(dbPath, targetFolder: Path.Combine(GetDefaultBackupDirectory(), "PreRestore"));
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
        return preRestorePath;
    }

    public static async Task<string> CreateFullPortableArchiveAsync(
        string dbPath,
        string? attachmentsDir,
        string outputZipPath,
        CancellationToken ct = default)
    {
        if (!File.Exists(dbPath))
            throw new FileNotFoundException("ملف قاعدة البيانات غير موجود.", dbPath);

        var outDir = Path.GetDirectoryName(outputZipPath);
        if (!string.IsNullOrWhiteSpace(outDir))
            Directory.CreateDirectory(outDir);

        var tempDir = Path.Combine(Path.GetTempPath(), $"hisba_archive_{Guid.NewGuid():N}");
        var tempDbPath = Path.Combine(tempDir, "buffet_manager.db");
        var tempZipPath = outputZipPath + $".{Guid.NewGuid():N}.tmp";

        Directory.CreateDirectory(tempDir);
        try
        {
            await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                TryCheckpointWal(dbPath);

                var srcConnStr = new SqliteConnectionStringBuilder { DataSource = dbPath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString();
                var dstConnStr = new SqliteConnectionStringBuilder { DataSource = tempDbPath, Pooling = false }.ToString();
                using (var src = new SqliteConnection(srcConnStr))
                using (var dst = new SqliteConnection(dstConnStr))
                {
                    src.Open();
                    dst.Open();
                    src.BackupDatabase(dst);
                }

                using var fs = new FileStream(tempZipPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
                using var zip = new ZipArchive(fs, ZipArchiveMode.Create);

                zip.CreateEntryFromFile(tempDbPath, "buffet_manager.db", CompressionLevel.Optimal);

                int attachmentCount = 0;
                if (!string.IsNullOrWhiteSpace(attachmentsDir) && Directory.Exists(attachmentsDir))
                {
                    foreach (var file in Directory.EnumerateFiles(attachmentsDir, "*", SearchOption.AllDirectories))
                    {
                        ct.ThrowIfCancellationRequested();
                        var rel = Path.GetRelativePath(attachmentsDir, file).Replace('\\', '/');
                        zip.CreateEntryFromFile(file, $"Attachments/{rel}", CompressionLevel.Optimal);
                        attachmentCount++;
                    }
                }

                var manifestJson = JsonSerializer.Serialize(new
                {
                    createdAtUtc = DateTime.UtcNow,
                    machineName = Environment.MachineName,
                    attachmentCount,
                    note = "DPAPI-encrypted secrets (e.g. GeminiApiKey) are bound to the original Windows user and must be re-entered on another PC."
                }, new JsonSerializerOptions { WriteIndented = true });

                var manifestEntry = zip.CreateEntry("manifest.json");
                using var writer = new StreamWriter(manifestEntry.Open(), Encoding.UTF8);
                writer.Write(manifestJson);
            }, ct).ConfigureAwait(false);

            File.Move(tempZipPath, outputZipPath, overwrite: true);
            return outputZipPath;
        }
        finally
        {
            try { if (File.Exists(tempZipPath)) File.Delete(tempZipPath); } catch { }
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    public static async Task<RestoreExecutionResult> RestoreFullArchiveOrDbAsync(
        string archiveOrDbPath,
        string dbPath,
        string? attachmentsDir = null,
        CancellationToken ct = default)
    {
        if (!File.Exists(archiveOrDbPath))
            throw new FileNotFoundException("ملف النسخة الاحتياطية غير موجود.", archiveOrDbPath);

        return await Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            var targetAttachmentsDir = string.IsNullOrWhiteSpace(attachmentsDir) ? GetAttachmentsDirectory() : attachmentsDir;
            int restoredAttachments = 0;
            string? preRestorePath;

            if (string.Equals(Path.GetExtension(archiveOrDbPath), ".zip", StringComparison.OrdinalIgnoreCase))
            {
                var tempDir = Path.Combine(Path.GetTempPath(), $"hisba_restore_{Guid.NewGuid():N}");
                Directory.CreateDirectory(tempDir);
                try
                {
                    var fullTempRoot = Path.GetFullPath(tempDir) + Path.DirectorySeparatorChar;
                    using (var zip = ZipFile.OpenRead(archiveOrDbPath))
                    {
                        foreach (var entry in zip.Entries)
                        {
                            ct.ThrowIfCancellationRequested();
                            if (string.IsNullOrEmpty(entry.Name))
                                continue;

                            var destPath = Path.GetFullPath(Path.Combine(tempDir, entry.FullName));
                            if (!destPath.StartsWith(fullTempRoot, StringComparison.OrdinalIgnoreCase))
                                throw new InvalidOperationException("مسار غير صالح داخل الأرشيف.");

                            var parent = Path.GetDirectoryName(destPath);
                            if (!string.IsNullOrWhiteSpace(parent))
                                Directory.CreateDirectory(parent);

                            entry.ExtractToFile(destPath, overwrite: true);
                        }
                    }

                    var extractedDb = Path.Combine(tempDir, "buffet_manager.db");
                    if (!File.Exists(extractedDb))
                    {
                        extractedDb = Directory.EnumerateFiles(tempDir, "*.db", SearchOption.TopDirectoryOnly).FirstOrDefault()
                            ?? throw new InvalidOperationException("لا يحتوي الأرشيف على قاعدة بيانات صالحة (buffet_manager.db).");
                    }

                    preRestorePath = RestoreDatabaseFileOnly(extractedDb, dbPath);

                    var extractedAttachments = Path.Combine(tempDir, "Attachments");
                    if (Directory.Exists(extractedAttachments))
                    {
                        Directory.CreateDirectory(targetAttachmentsDir);
                        var targetRoot = Path.GetFullPath(targetAttachmentsDir) + Path.DirectorySeparatorChar;
                        foreach (var srcFile in Directory.EnumerateFiles(extractedAttachments, "*", SearchOption.AllDirectories))
                        {
                            ct.ThrowIfCancellationRequested();
                            var rel = Path.GetRelativePath(extractedAttachments, srcFile);
                            var dstFile = Path.GetFullPath(Path.Combine(targetAttachmentsDir, rel));
                            if (!dstFile.StartsWith(targetRoot, StringComparison.OrdinalIgnoreCase))
                                continue;
                            var dstParent = Path.GetDirectoryName(dstFile);
                            if (!string.IsNullOrWhiteSpace(dstParent))
                                Directory.CreateDirectory(dstParent);
                            File.Copy(srcFile, dstFile, overwrite: true);
                            restoredAttachments++;
                        }
                    }
                }
                finally
                {
                    try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
                }
            }
            else
            {
                preRestorePath = RestoreDatabaseFileOnly(archiveOrDbPath, dbPath);
            }

            bool needsApiKeyReentry = CheckAndClearUndecryptableGeminiKey(dbPath);
            return new RestoreExecutionResult(preRestorePath, restoredAttachments, needsApiKeyReentry);
        }, ct).ConfigureAwait(false);
    }

    private static bool CheckAndClearUndecryptableGeminiKey(string dbPath)
    {
        if (!File.Exists(dbPath) || !OperatingSystem.IsWindows())
            return false;

        try
        {
            var connStr = new SqliteConnectionStringBuilder { DataSource = dbPath, Pooling = false }.ToString();
            using var conn = new SqliteConnection(connStr);
            conn.Open();
            using var readCmd = conn.CreateCommand();
            readCmd.CommandText = "SELECT GeminiApiKey FROM AppSettings LIMIT 1;";
            var rawVal = Convert.ToString(readCmd.ExecuteScalar());
            if (string.IsNullOrWhiteSpace(rawVal))
                return false;

            if (!SecretProtectionService.TryUnprotect(rawVal, out _, out var failed) && failed)
            {
                using var clearCmd = conn.CreateCommand();
                clearCmd.CommandText = "UPDATE AppSettings SET GeminiApiKey = NULL;";
                clearCmd.ExecuteNonQuery();
                return true;
            }
        }
        catch (Exception ex)
        {
            AppLogger.LogWarning("BackupService.CheckAndClearUndecryptableGeminiKey", "Could not inspect restored GeminiApiKey", ex);
        }

        return false;
    }

    public static StorageFootprintInfo GetStorageFootprint(string dbPath, string? backupDir = null)
    {
        long dbBytes = File.Exists(dbPath) ? new FileInfo(dbPath).Length : 0;
        long walBytes = 0;
        foreach (var suffix in new[] { "-wal", "-shm" })
        {
            var p = dbPath + suffix;
            if (File.Exists(p))
                walBytes += new FileInfo(p).Length;
        }

        var (attachmentsBytes, attachmentsCount) = GetDirectoryStats(GetAttachmentsDirectory());
        var (scanQueueBytes, _) = GetDirectoryStats(GetScanQueueDirectory());
        var (backupsBytes, _) = GetDirectoryStats(string.IsNullOrWhiteSpace(backupDir) ? GetDefaultBackupDirectory() : backupDir);

        return new StorageFootprintInfo(dbBytes, walBytes, attachmentsBytes, attachmentsCount, scanQueueBytes, backupsBytes);
    }

    private static (long Bytes, int Count) GetDirectoryStats(string dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            return (0, 0);

        long total = 0;
        int count = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                try
                {
                    total += new FileInfo(file).Length;
                    count++;
                }
                catch { }
            }
        }
        catch { }

        return (total, count);
    }

    public static async Task<AttachmentCleanupResult> PruneOrphanedAndAgedAttachmentsAsync(
        BuffetDbContext db,
        string attachmentsDir,
        int orphanMinAgeDays = 7,
        int? agedClosedCycleDays = null,
        string? archiveZipBeforeDeletePath = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(attachmentsDir) || !Directory.Exists(attachmentsDir))
            return new AttachmentCleanupResult(0, 0, 0, null);

        var referencedInvoices = await db.Invoices
            .Include(i => i.Cycle)
            .Where(i => i.ImagePath != null && i.ImagePath != string.Empty)
            .Select(i => new
            {
                i.Id,
                i.ImagePath,
                IsClosed = i.Cycle != null && i.Cycle.IsClosed,
                EndOrStartDate = i.Cycle != null ? (i.Cycle.EndDate ?? i.Cycle.StartDate) : i.InvoiceDate
            })
            .ToListAsync(ct);

        var activeInboxPaths = await db.MobileInboxItems
            .AsNoTracking()
            .Where(m => m.ImagePath != null && m.ImagePath != string.Empty)
            .Select(m => m.ImagePath!)
            .ToListAsync(ct);

        var activeScanPaths = await db.PendingScanJobs
            .AsNoTracking()
            .Where(j => j.ImageFilePath != null && j.ImageFilePath != string.Empty)
            .Select(j => j.ImageFilePath)
            .ToListAsync(ct);

        var referencedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in referencedInvoices.Select(x => x.ImagePath!).Concat(activeInboxPaths).Concat(activeScanPaths))
        {
            referencedSet.Add(NormalizeComparablePath(p));
        }

        int orphansDeleted = 0;
        int agedDeleted = 0;
        long bytesFreed = 0;
        var orphanCutoffUtc = DateTime.UtcNow.AddDays(-Math.Max(0, orphanMinAgeDays));

        foreach (var file in Directory.EnumerateFiles(attachmentsDir, "*", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            var norm = NormalizeComparablePath(file);
            if (referencedSet.Contains(norm))
                continue;

            try
            {
                var info = new FileInfo(file);
                if (orphanMinAgeDays > 0 && info.LastWriteTimeUtc > orphanCutoffUtc)
                    continue;

                var len = info.Length;
                info.Delete();
                orphansDeleted++;
                bytesFreed += len;
            }
            catch (Exception ex)
            {
                AppLogger.LogWarning("BackupService.PruneOrphans", $"Failed deleting orphan {file}", ex);
            }
        }

        string? createdArchivePath = null;
        if (agedClosedCycleDays.HasValue && agedClosedCycleDays.Value > 0)
        {
            var closedCutoff = DateTime.Today.AddDays(-agedClosedCycleDays.Value);
            var protectedByActiveOrInbox = new HashSet<string>(
                referencedInvoices.Where(x => !x.IsClosed || x.EndOrStartDate >= closedCutoff).Select(x => NormalizeComparablePath(x.ImagePath!))
                    .Concat(activeInboxPaths.Select(NormalizeComparablePath))
                    .Concat(activeScanPaths.Select(NormalizeComparablePath)),
                StringComparer.OrdinalIgnoreCase);

            var agedCandidates = referencedInvoices
                .Where(x => x.IsClosed && x.EndOrStartDate < closedCutoff)
                .Where(x => !protectedByActiveOrInbox.Contains(NormalizeComparablePath(x.ImagePath!)))
                .ToList();

            var filesToArchive = agedCandidates
                .Select(x => x.ImagePath!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(File.Exists)
                .ToList();

            if (filesToArchive.Count > 0 && !string.IsNullOrWhiteSpace(archiveZipBeforeDeletePath))
            {
                var dir = Path.GetDirectoryName(archiveZipBeforeDeletePath);
                if (!string.IsNullOrWhiteSpace(dir))
                    Directory.CreateDirectory(dir);

                var tmpZip = archiveZipBeforeDeletePath + $".{Guid.NewGuid():N}.tmp";
                using (var fs = new FileStream(tmpZip, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
                {
                    foreach (var f in filesToArchive)
                    {
                        ct.ThrowIfCancellationRequested();
                        zip.CreateEntryFromFile(f, Path.GetFileName(f), CompressionLevel.Optimal);
                    }
                }
                File.Move(tmpZip, archiveZipBeforeDeletePath, overwrite: true);
                createdArchivePath = archiveZipBeforeDeletePath;
            }

            foreach (var f in filesToArchive)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var info = new FileInfo(f);
                    var len = info.Length;
                    info.Delete();
                    agedDeleted++;
                    bytesFreed += len;
                }
                catch (Exception ex)
                {
                    AppLogger.LogWarning("BackupService.PruneAged", $"Failed deleting aged attachment {f}", ex);
                }
            }

            if (agedCandidates.Count > 0)
            {
                var candidateIds = agedCandidates.Select(c => c.Id).ToHashSet();
                var entities = await db.Invoices.Where(i => candidateIds.Contains(i.Id)).ToListAsync(ct);
                using (db.BeginAuditSuppressedScope())
                {
                    foreach (var inv in entities)
                    {
                        if (!string.IsNullOrEmpty(inv.ImagePath) && !File.Exists(inv.ImagePath))
                            inv.ImagePath = null;
                    }
                    await db.SaveChangesAsync(ct);
                }
            }
        }

        return new AttachmentCleanupResult(orphansDeleted, agedDeleted, bytesFreed, createdArchivePath);
    }

    private static string NormalizeComparablePath(string path)
    {
        try
        {
            return Path.GetFullPath(path.Trim());
        }
        catch
        {
            return path.Trim();
        }
    }
}
