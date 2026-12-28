using System.Text.Encodings.Web;
using System.Text.Json;
using BuffetManager.Core.Data;
using BuffetManager.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace BuffetManager.Core.Services;

public sealed record PagedAuditLogResult(IReadOnlyList<AuditLog> Items, int TotalCount);

public class AuditLogService
{
    private readonly BuffetDbContext _db;

    public static readonly JsonSerializerOptions SafeJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false
    };

    public AuditLogService(BuffetDbContext db)
    {
        _db = db;
    }

    public async Task RecordAsync(
        AuditActionType actionType,
        string entityType,
        int? entityId,
        int? cycleId,
        string summary,
        string actor = "الضابط المسؤول",
        object? oldValues = null,
        object? newValues = null,
        CancellationToken ct = default)
    {
        var entry = new AuditLog
        {
            TimestampUtc = DateTime.UtcNow,
            ActionType = actionType,
            EntityType = entityType,
            EntityId = entityId,
            CycleId = cycleId,
            Actor = string.IsNullOrWhiteSpace(actor) ? "الضابط المسؤول" : actor.Trim(),
            Summary = summary.Length > 500 ? summary[..500] : summary,
            OldValuesJson = oldValues == null ? null : JsonSerializer.Serialize(oldValues, SafeJsonOptions),
            NewValuesJson = newValues == null ? null : JsonSerializer.Serialize(newValues, SafeJsonOptions)
        };

        _db.AuditLogs.Add(entry);
        await _db.SaveChangesAsync(ct);
    }

    private IQueryable<AuditLog> BuildFilteredQuery(AuditLogFilterDto filter)
    {
        var q = _db.AuditLogs.AsNoTracking().AsQueryable();

        if (!string.IsNullOrWhiteSpace(filter.EntityType) && filter.EntityType != "الكل")
            q = q.Where(a => a.EntityType == filter.EntityType);

        if (filter.ActionType.HasValue)
            q = q.Where(a => a.ActionType == filter.ActionType.Value);

        if (filter.CycleId.HasValue)
            q = q.Where(a => a.CycleId == filter.CycleId.Value);

        if (!string.IsNullOrWhiteSpace(filter.SearchText))
        {
            var term = filter.SearchText.Trim();
            var pattern = $"%{EscapeLikePattern(term)}%";
            q = q.Where(a =>
                EF.Functions.Like(a.Summary, pattern, "\\") ||
                EF.Functions.Like(a.EntityType, pattern, "\\") ||
                EF.Functions.Like(a.Actor, pattern, "\\"));
        }

        return q;
    }

    private static string EscapeLikePattern(string term) =>
        term.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);

    public async Task<List<AuditLog>> QueryAsync(AuditLogFilterDto? filter = null, CancellationToken ct = default)
    {
        filter ??= new AuditLogFilterDto();
        var maxRows = Math.Clamp(filter.MaxRows, 10, 1000);
        return await BuildFilteredQuery(filter)
            .OrderByDescending(a => a.TimestampUtc)
            .ThenByDescending(a => a.Id)
            .Take(maxRows)
            .ToListAsync(ct);
    }

    public async Task<PagedAuditLogResult> QueryPagedAsync(AuditLogFilterDto? filter = null, CancellationToken ct = default)
    {
        filter ??= new AuditLogFilterDto();
        var q = BuildFilteredQuery(filter);
        var total = await q.CountAsync(ct);

        var pageSize = Math.Clamp(filter.PageSize, 10, 250);
        var pageIndex = Math.Max(0, filter.PageIndex);
        if (total > 0 && pageIndex * pageSize >= total)
            pageIndex = (total - 1) / pageSize;

        var items = await q
            .OrderByDescending(a => a.TimestampUtc)
            .ThenByDescending(a => a.Id)
            .Skip(pageIndex * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        return new PagedAuditLogResult(items, total);
    }
}
