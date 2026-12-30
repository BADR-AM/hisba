using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using BuffetManager.Core.Data;
using BuffetManager.Core.Models;
using BuffetManager.Core.OfflineAi;
using Microsoft.EntityFrameworkCore;

namespace BuffetManager.Core.Services;

/// <summary>
/// طابور العمل دون إنترنت لماسح الفواتير (Gemini AI) مع حفظ محلي فوري وإعادة محاولة تلقائية كل 60 ثانية
/// </summary>
public sealed class OfflineScanQueueService : IDisposable
{
    private readonly IDbContextFactory<BuffetDbContext> _dbFactory;
    private readonly GeminiInvoiceScannerService _scanner;
    private readonly IOfflineInvoiceOcrService? _offlineOcrFallback;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ConcurrentDictionary<int, CancellationTokenSource> _activeJobTokens = new();
    private readonly ConcurrentDictionary<int, byte> _cancelledJobIds = new();
    private readonly object _workerSync = new();
    private CancellationTokenSource? _workerCts;
    private int _rescanRequested;

    public OfflineScanQueueService(
        IDbContextFactory<BuffetDbContext> dbFactory,
        GeminiInvoiceScannerService scanner,
        IOfflineInvoiceOcrService? offlineOcrFallback = null)
    {
        _dbFactory = dbFactory;
        _scanner = scanner;
        _offlineOcrFallback = offlineOcrFallback;
    }

    public event Action? QueueChanged;

    public void StartBackgroundWorker()
    {
        lock (_workerSync)
        {
            if (_workerCts != null) return;
            _workerCts = new CancellationTokenSource();
            var token = _workerCts.Token;
            _ = Task.Run(() => WorkerLoopAsync(token));
        }
    }

    public void Stop()
    {
        CancellationTokenSource? cts;
        lock (_workerSync)
        {
            cts = _workerCts;
            _workerCts = null;
        }
        if (cts != null)
        {
            try { cts.Cancel(); } catch { }
            try { cts.Dispose(); } catch { }
        }
    }

    private async Task WorkerLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(60));
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (_offlineOcrFallback != null || NetworkInterface.GetIsNetworkAvailable())
                {
                    await ProcessPendingJobsAsync(ct);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // Keep periodic worker alive across transient failures
            }

            try
            {
                if (!await timer.WaitForNextTickAsync(ct)) break;
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    public async Task<PendingScanJob> EnqueueAsync(
        string sourceImagePath,
        InvoiceSourceType sourceTypeHint = InvoiceSourceType.Gameya,
        string? notes = null,
        int? mobileInboxItemId = null)
    {
        var localCopy = BackupService.SaveScanQueueCopy(sourceImagePath);
        try
        {
            var job = new PendingScanJob
            {
                ImageFilePath = localCopy,
                CreatedAtUtc = DateTime.UtcNow,
                Status = PendingScanStatus.Queued,
                SourceTypeHint = sourceTypeHint,
                Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim(),
                MobileInboxItemId = mobileInboxItemId
            };

            await using var db = await _dbFactory.CreateDbContextAsync();
            db.PendingScanJobs.Add(job);
            await db.SaveChangesAsync();

            QueueChanged?.Invoke();
            return job;
        }
        catch
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(localCopy) && File.Exists(localCopy))
                    File.Delete(localCopy);
            }
            catch { }
            throw;
        }
    }

    public async Task<int> GetActionableCountAsync()
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        return await db.PendingScanJobs.CountAsync(j =>
            j.Status == PendingScanStatus.Queued ||
            j.Status == PendingScanStatus.Processing ||
            j.Status == PendingScanStatus.Failed ||
            j.Status == PendingScanStatus.NeedsReview);
    }

    public async Task<List<PendingScanJob>> GetAllJobsAsync()
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        return await db.PendingScanJobs
            .OrderByDescending(j => j.Id)
            .Take(100)
            .ToListAsync();
    }

    public async Task<PendingScanJob?> ProcessSingleJobAsync(int jobId, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            return await ProcessJobCoreAsync(jobId, ct);
        }
        finally
        {
            _gate.Release();
            QueueChanged?.Invoke();
        }
    }

    public Task TriggerImmediateProcessAsync()
    {
        Interlocked.Exchange(ref _rescanRequested, 1);
        CancellationToken ct;
        lock (_workerSync)
        {
            ct = _workerCts?.Token ?? CancellationToken.None;
        }
        return Task.Run(() => ProcessPendingJobsAsync(ct));
    }

    public async Task<int> ResetFailedRetriesAsync(bool includePermanentFailures = true, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var failedJobs = await db.PendingScanJobs
            .Where(j => j.Status == PendingScanStatus.Failed &&
                        (includePermanentFailures ? j.RetryCount >= 1 : j.RetryCount < 15))
            .ToListAsync(ct);

        int resetCount = 0;
        foreach (var job in failedJobs)
        {
            if (string.IsNullOrWhiteSpace(job.ImageFilePath) || !File.Exists(job.ImageFilePath))
                continue;
            job.RetryCount = 0;
            job.Status = PendingScanStatus.Queued;
            job.ErrorMessage = null;
            resetCount++;
        }

        if (resetCount > 0)
        {
            await db.SaveChangesAsync(ct);
            QueueChanged?.Invoke();
        }
        return resetCount;
    }

    public Task<int> ProcessPendingJobsAsync(CancellationToken ct = default)
        => ProcessPendingJobsAsync(resetFailedRetries: false, ct);

    public async Task<int> ProcessPendingJobsAsync(bool resetFailedRetries, CancellationToken ct = default)
    {
        if (resetFailedRetries)
        {
            await ResetFailedRetriesAsync(includePermanentFailures: true, ct);
        }

        if (!await _gate.WaitAsync(0, ct))
        {
            Interlocked.Exchange(ref _rescanRequested, 1);
            return 0;
        }

        int processedCount = 0;
        bool anyStateChanged = false;
        try
        {
            do
            {
                Interlocked.Exchange(ref _rescanRequested, 0);
                await using var db = await _dbFactory.CreateDbContextAsync(ct);

                // Recover any jobs left in Processing state from an interrupted session
                var staleProcessing = await db.PendingScanJobs
                    .Where(j => j.Status == PendingScanStatus.Processing)
                    .ToListAsync(ct);
                if (staleProcessing.Count > 0)
                {
                    foreach (var orphan in staleProcessing)
                        orphan.Status = PendingScanStatus.Queued;
                    await db.SaveChangesAsync(ct);
                    anyStateChanged = true;
                }

                var settings = await db.AppSettings.AsNoTracking().FirstOrDefaultAsync(ct);
                await CleanupOldCompletedJobsAsync(settings?.CompletedScanImageRetentionDays ?? 30, ct);

                var apiKey = SecretProtectionService.Unprotect(settings?.GeminiApiKey);
                if (string.IsNullOrWhiteSpace(apiKey) && _offlineOcrFallback == null)
                    return processedCount;

                var candidateIds = await db.PendingScanJobs
                    .Where(j => (j.Status == PendingScanStatus.Queued || j.Status == PendingScanStatus.Failed) && j.RetryCount < 15)
                    .OrderBy(j => j.Id)
                    .Select(j => j.Id)
                    .ToListAsync(ct);

                foreach (var jobId in candidateIds)
                {
                    if (ct.IsCancellationRequested) break;
                    var updated = await ProcessJobCoreAsync(jobId, ct);
                    if (updated != null)
                    {
                        anyStateChanged = true;
                        if (updated.Status == PendingScanStatus.NeedsReview)
                            processedCount++;
                    }
                }
            }
            while (!ct.IsCancellationRequested && Interlocked.CompareExchange(ref _rescanRequested, 0, 1) == 1);
        }
        finally
        {
            _gate.Release();
            if (anyStateChanged)
                QueueChanged?.Invoke();
        }

        return processedCount;
    }

    private async Task<PendingScanJob?> ProcessJobCoreAsync(int jobId, CancellationToken ct)
    {
        using var jobCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (_activeJobTokens.TryGetValue(jobId, out var oldCts))
            try { oldCts.Cancel(); } catch { }
        _activeJobTokens[jobId] = jobCts;

        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(jobCts.Token);
            var job = await db.PendingScanJobs.FindAsync(new object[] { jobId }, jobCts.Token);
            if (job == null) return null;

            var settings = await db.AppSettings.AsNoTracking().FirstOrDefaultAsync(jobCts.Token);
            var apiKey = SecretProtectionService.Unprotect(settings?.GeminiApiKey);
            var model = GeminiInvoiceScannerService.UpgradeRetiredOrDefaultModel(settings?.GeminiModel);

            if (!File.Exists(job.ImageFilePath))
            {
                job.Status = PendingScanStatus.Failed;
                job.ErrorMessage = "ملف الصورة غير موجود على القرص.";
                return await TrySaveJobAsync(db, job, jobCts.Token) ? job : null;
            }

            if (string.IsNullOrWhiteSpace(apiKey))
            {
                if (await TryRunOfflineOcrFallbackAsync(db, job, jobCts.Token))
                    return await TrySaveJobAsync(db, job, jobCts.Token) ? job : null;

                job.Status = PendingScanStatus.Failed;
                job.ErrorMessage = "مفتاح Gemini API غير مضبوط في الإعدادات.";
                return await TrySaveJobAsync(db, job, jobCts.Token) ? job : null;
            }

            job.Status = PendingScanStatus.Processing;
            job.ErrorMessage = null;
            if (!await TrySaveJobAsync(db, job, jobCts.Token))
                return null;

            try
            {
                var catalog = await db.CatalogItems.AsNoTracking().ToListAsync(jobCts.Token);
                var aliases = await db.CatalogItemAliases.AsNoTracking().ToListAsync(jobCts.Token);
                var categories = await db.ItemCategories.AsNoTracking().OrderBy(c => c.Id).ToListAsync(jobCts.Token);
                var scanExec = await _scanner.ScanInvoiceToRawJsonWithModelInfoAsync(job.ImageFilePath, apiKey, catalog, model, jobCts.Token, aliases, categories);
                if (scanExec.SwitchedFromRetiredModel && !string.IsNullOrWhiteSpace(scanExec.EffectiveModel))
                {
                    var trackedSettings = await db.AppSettings.FirstOrDefaultAsync(jobCts.Token);
                    if (trackedSettings != null && !string.Equals(trackedSettings.GeminiModel, scanExec.EffectiveModel, StringComparison.OrdinalIgnoreCase))
                    {
                        using (db.BeginAuditSuppressedScope())
                        {
                            trackedSettings.GeminiModel = scanExec.EffectiveModel;
                        }
                    }
                }
                job.RawJsonResult = scanExec.RawJson;
                job.Status = PendingScanStatus.NeedsReview;
                job.ErrorMessage = scanExec.SwitchedFromRetiredModel
                    ? $"تم التبديل التلقائي إلى موديل {scanExec.EffectiveModel} بعد تقاعد الموديل السابق."
                    : null;
                return await TrySaveJobAsync(db, job, jobCts.Token) ? job : null;
            }
            catch (OperationCanceledException) when (_cancelledJobIds.TryRemove(jobId, out _) || (jobCts.IsCancellationRequested && !ct.IsCancellationRequested))
            {
                // Job was cancelled/deleted mid-flight by user (including HttpClient TaskCanceledException)
                return null;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // App shutdown/worker stop — leave job Queued without burning RetryCount
                job.Status = PendingScanStatus.Queued;
                return await TrySaveJobAsync(db, job, CancellationToken.None) ? null : null;
            }
            catch (Exception ex) when (IsTransientOrNetworkException(ex))
            {
                if (await TryRunOfflineOcrFallbackAsync(db, job, jobCts.Token))
                    return await TrySaveJobAsync(db, job, CancellationToken.None) ? job : null;

                job.Status = PendingScanStatus.Failed;
                if (ex is HttpRequestException { StatusCode: null })
                {
                    // Offline LAN / unreachable network: cap retries at 14 so job auto-recovers once internet returns
                    job.RetryCount = Math.Min(job.RetryCount + 1, 14);
                }
                else
                {
                    job.RetryCount++;
                }
                job.ErrorMessage = $"بانتظار تحسن الاتصال بالإنترنت/الخدمة: {ex.Message}";
                return await TrySaveJobAsync(db, job, CancellationToken.None) ? job : null;
            }
            catch (Exception ex)
            {
                job.Status = PendingScanStatus.Failed;
                job.RetryCount = IsPermanentFailure(ex) ? 15 : job.RetryCount + 1;
                job.ErrorMessage = ex.Message;
                return await TrySaveJobAsync(db, job, CancellationToken.None) ? job : null;
            }
        }
        finally
        {
            _activeJobTokens.TryRemove(new KeyValuePair<int, CancellationTokenSource>(jobId, jobCts));
        }
    }

    private async Task<bool> TryRunOfflineOcrFallbackAsync(
        BuffetDbContext db,
        PendingScanJob job,
        CancellationToken ct)
    {
        if (_offlineOcrFallback == null || !File.Exists(job.ImageFilePath))
            return false;

        try
        {
            var catalog = await db.CatalogItems.AsNoTracking().ToListAsync(ct);
            var aliases = await db.CatalogItemAliases.AsNoTracking().ToListAsync(ct);
            var categories = await db.ItemCategories.AsNoTracking().OrderBy(c => c.Id).ToListAsync(ct);

            var res = await _offlineOcrFallback.TryExtractInvoiceOfflineAsync(
                job.ImageFilePath, catalog, aliases, categories, ct);
            if (!res.Success || string.IsNullOrWhiteSpace(res.RawJson))
                return false;

            job.RawJsonResult = res.RawJson;
            job.Status = PendingScanStatus.NeedsReview;
            job.ErrorMessage = string.IsNullOrWhiteSpace(res.WarningMessage)
                ? "[OCR محلي أوفلاين] تمت القراءة بدون Gemini — راجع الأسعار والبنود بعناية."
                : $"[OCR محلي أوفلاين] {res.WarningMessage}";
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.LogWarning("OfflineScanQueue.OcrFallback", ex.Message);
            return false;
        }
    }

    private static async Task<bool> TrySaveJobAsync(
        BuffetDbContext db,
        PendingScanJob job,
        CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            // Job row was deleted concurrently while scan was in-flight
            return false;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    public async Task MarkJobCompletedAsync(int jobId, int? resultingInvoiceId = null)
    {
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            var job = await db.PendingScanJobs.FindAsync(jobId);
            if (job == null) return;
            job.Status = PendingScanStatus.Completed;
            job.CompletedAtUtc = DateTime.UtcNow;
            if (resultingInvoiceId.HasValue && resultingInvoiceId.Value > 0)
                job.ResultingInvoiceId = resultingInvoiceId.Value;
            await db.SaveChangesAsync();
            QueueChanged?.Invoke();
        }
        catch (DbUpdateConcurrencyException)
        {
            // Ignore if already deleted
        }
    }

    public async Task DeleteJobAsync(int jobId)
    {
        _cancelledJobIds[jobId] = 0;
        if (_activeJobTokens.TryGetValue(jobId, out var activeCts))
        {
            try { activeCts.Cancel(); } catch { }
        }

        await _gate.WaitAsync();
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            var job = await db.PendingScanJobs.FindAsync(jobId);
            if (job == null) return;
            var path = job.ImageFilePath;
            db.PendingScanJobs.Remove(job);
            await db.SaveChangesAsync();

            try
            {
                if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                    File.Delete(path);
            }
            catch { }

            QueueChanged?.Invoke();
        }
        catch (DbUpdateConcurrencyException)
        {
            // Ignore if deleted concurrently
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<int> CleanupOldCompletedJobsAsync(int retentionDays = 30, CancellationToken ct = default)
    {
        if (retentionDays <= 0) return 0;

        var cutoff = DateTime.UtcNow.AddDays(-retentionDays);
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var stale = await db.PendingScanJobs
            .Where(j => j.Status == PendingScanStatus.Completed && (j.CompletedAtUtc ?? j.CreatedAtUtc) < cutoff)
            .ToListAsync(ct);

        if (stale.Count == 0) return 0;

        foreach (var job in stale)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(job.ImageFilePath) && File.Exists(job.ImageFilePath))
                    File.Delete(job.ImageFilePath);
            }
            catch { }
        }

        db.PendingScanJobs.RemoveRange(stale);
        await db.SaveChangesAsync(ct);
        return stale.Count;
    }

    private static bool IsTransientOrNetworkException(Exception ex)
    {
        if (ex is TaskCanceledException) return true;
        if (ex is HttpRequestException httpEx)
        {
            return httpEx.StatusCode is null
                or HttpStatusCode.TooManyRequests
                or HttpStatusCode.InternalServerError
                or HttpStatusCode.BadGateway
                or HttpStatusCode.ServiceUnavailable
                or HttpStatusCode.GatewayTimeout;
        }
        return false;
    }

    private static bool IsPermanentFailure(Exception ex) =>
        ex is FileNotFoundException ||
        (ex is HttpRequestException httpEx && httpEx.StatusCode is
            HttpStatusCode.BadRequest or
            HttpStatusCode.Unauthorized or
            HttpStatusCode.Forbidden);

    public void Dispose()
    {
        Stop();
        foreach (var kv in _activeJobTokens)
        {
            if (_activeJobTokens.TryRemove(kv.Key, out var cts))
            {
                try { cts.Cancel(); } catch { }
                try { cts.Dispose(); } catch { }
            }
        }
        try { _gate.Dispose(); } catch { }
    }
}
