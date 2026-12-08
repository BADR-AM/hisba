using System.Text.Encodings.Web;
using System.Text.Json;
using BuffetManager.Core.Data;
using BuffetManager.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace BuffetManager.Core.Services;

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

    public async Task<List<AuditLog>> QueryAsync(AuditLogFilterDto? filter = null, CancellationToken ct = default)
    {
        filter ??= new AuditLogFilterDto();
        var q = _db.AuditLogs.AsNoTracking().AsQueryable();

        if (!string.IsNullOrWhiteSpace(filter.EntityType) && filter.EntityType != "الكل")
            q = q.Where(a => a.EntityType == filter.EntityType);

        if (filter.ActionType.HasValue)
            q = q.Where(a => a.ActionType == filter.ActionType.Value);

        if (filter.CycleId.HasValue)
            q = q.Where(a => a.CycleId == filter.CycleId.Value);

        var maxRows = Math.Clamp(filter.MaxRows, 10, 1000);
        var list = await q
            .OrderByDescending(a => a.TimestampUtc)
            .ThenByDescending(a => a.Id)
            .Take(maxRows)
            .ToListAsync(ct);

        if (!string.IsNullOrWhiteSpace(filter.SearchText))
        {
            var term = filter.SearchText.Trim();
            list = list.Where(a =>
                a.Summary.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                a.EntityType.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                a.Actor.Contains(term, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        return list;
    }
}
