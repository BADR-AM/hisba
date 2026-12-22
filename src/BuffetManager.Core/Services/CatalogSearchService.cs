using System.Data;
using BuffetManager.Core.Data;
using BuffetManager.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace BuffetManager.Core.Services;

public sealed record CatalogSearchHit(
    CatalogItem Item,
    double Score,
    string MatchSource);

/// <summary>
/// #27 البحث الفائق والمطابقة الذكية عبر SQLite FTS5 + المرادفات المتعلمة + التطابق التقريبي السريع.
/// </summary>
public static class CatalogSearchService
{
    public static async Task EnsureFtsTableAsync(BuffetDbContext db, CancellationToken ct = default)
    {
        await db.Database.ExecuteSqlRawAsync("""
            CREATE VIRTUAL TABLE IF NOT EXISTS CatalogFts USING fts5(
                CatalogItemId UNINDEXED,
                Barcode,
                NameText,
                AliasesText,
                tokenize='unicode61 remove_diacritics 2'
            );
            """, ct);
    }

    public static async Task InvalidateIndexAsync(BuffetDbContext db, CancellationToken ct = default)
    {
        try
        {
            if (!db.Database.IsRelational())
                return;

            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open)
                await conn.OpenAsync(ct);

            await using var checkCmd = conn.CreateCommand();
            checkCmd.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
            checkCmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='CatalogFts';";
            var exists = Convert.ToInt32(await checkCmd.ExecuteScalarAsync(ct)) > 0;
            if (!exists) return;

            await using var delCmd = conn.CreateCommand();
            delCmd.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
            delCmd.CommandText = "DELETE FROM CatalogFts;";
            await delCmd.ExecuteNonQueryAsync(ct);
        }
        catch (Exception ex)
        {
            AppLogger.LogWarning("CatalogSearchService.InvalidateIndex", ex.Message);
        }
    }

    public static async Task RebuildIndexAsync(BuffetDbContext db, CancellationToken ct = default)
    {
        await EnsureFtsTableAsync(db, ct);

        var items = await db.CatalogItems
            .AsNoTracking()
            .Select(c => new { c.Id, c.Name, c.NormalizedName, c.Barcode })
            .ToListAsync(ct);

        var aliases = await db.CatalogItemAliases
            .AsNoTracking()
            .Select(a => new { a.CatalogItemId, a.AliasName, a.NormalizedAlias })
            .ToListAsync(ct);

        var aliasesById = aliases
            .GroupBy(a => a.CatalogItemId)
            .ToDictionary(
                g => g.Key,
                g => string.Join(" ", g.Select(a => $"{a.AliasName} {a.NormalizedAlias}")));

        var conn = db.Database.GetDbConnection();
        if (conn.State != ConnectionState.Open)
            await conn.OpenAsync(ct);

        var activeDbTx = db.Database.CurrentTransaction?.GetDbTransaction();
        await using var ownedTx = activeDbTx == null ? await conn.BeginTransactionAsync(ct) : null;
        var tx = activeDbTx ?? ownedTx;
        await using (var delCmd = conn.CreateCommand())
        {
            delCmd.Transaction = tx;
            delCmd.CommandText = "DELETE FROM CatalogFts;";
            await delCmd.ExecuteNonQueryAsync(ct);
        }

        await using (var insCmd = conn.CreateCommand())
        {
            insCmd.Transaction = tx;
            insCmd.CommandText = """
                INSERT INTO CatalogFts (CatalogItemId, Barcode, NameText, AliasesText)
                VALUES ($id, $barcode, $nameText, $aliasesText);
                """;
            var pId = insCmd.CreateParameter(); pId.ParameterName = "$id"; insCmd.Parameters.Add(pId);
            var pBc = insCmd.CreateParameter(); pBc.ParameterName = "$barcode"; insCmd.Parameters.Add(pBc);
            var pName = insCmd.CreateParameter(); pName.ParameterName = "$nameText"; insCmd.Parameters.Add(pName);
            var pAlias = insCmd.CreateParameter(); pAlias.ParameterName = "$aliasesText"; insCmd.Parameters.Add(pAlias);

            foreach (var it in items)
            {
                var normName = string.IsNullOrWhiteSpace(it.NormalizedName)
                    ? GeminiInvoiceScannerService.NormalizeArabic(it.Name)
                    : it.NormalizedName;

                pId.Value = it.Id;
                pBc.Value = BarcodeService.NormalizeBarcode(it.Barcode) ?? string.Empty;
                pName.Value = $"{it.Name} {normName}".Trim();
                pAlias.Value = aliasesById.GetValueOrDefault(it.Id, string.Empty);
                await insCmd.ExecuteNonQueryAsync(ct);
            }
        }

        if (ownedTx != null)
            await ownedTx.CommitAsync(ct);
    }

    public static async Task<List<CatalogSearchHit>> SearchAsync(
        BuffetDbContext db,
        string query,
        int maxResults = 25,
        bool includeInactive = false,
        CancellationToken ct = default)
    {
        var activeQuery = db.CatalogItems
            .Include(c => c.Category)
            .Include(c => c.PreferredSupplier)
            .AsNoTracking();

        if (!includeInactive)
            activeQuery = activeQuery.Where(c => c.IsActive);

        if (string.IsNullOrWhiteSpace(query))
        {
            var top = await activeQuery.OrderBy(c => c.Name).Take(maxResults).ToListAsync(ct);
            return top.Select(c => new CatalogSearchHit(c, 1.0, "All")).ToList();
        }

        var trimmed = query.Trim();
        var normBarcode = BarcodeService.NormalizeBarcode(trimmed);
        if (!string.IsNullOrEmpty(normBarcode))
        {
            var exactBarcode = await activeQuery.FirstOrDefaultAsync(c => c.Barcode == normBarcode, ct);
            if (exactBarcode != null)
                return [new CatalogSearchHit(exactBarcode, 100.0, "Barcode")];
        }

        try
        {
            await EnsureFtsTableAsync(db, ct);
            if (await IsFtsEmptyWithCatalogRowsAsync(db, ct))
                await RebuildIndexAsync(db, ct);

            var ftsHits = await QueryFtsIdsAsync(db, trimmed, maxResults * 2, ct);
            if (ftsHits.Count > 0)
            {
                var ids = ftsHits.Select(x => x.Id).ToList();
                var map = await activeQuery
                    .Where(c => ids.Contains(c.Id))
                    .ToDictionaryAsync(c => c.Id, ct);

                var ordered = ftsHits
                    .Where(h => map.ContainsKey(h.Id))
                    .Select(h => new CatalogSearchHit(map[h.Id], Math.Abs(h.Rank) + 1.0, "FTS5"))
                    .Take(maxResults)
                    .ToList();

                if (ordered.Count > 0)
                    return ordered;
            }
        }
        catch (Exception ex)
        {
            AppLogger.LogWarning("CatalogSearchService.FtsFallback", ex.Message);
        }

        // Fallback & fuzzy typo tolerance (Levenshtein + token substring + learned aliases)
        var all = await activeQuery.OrderBy(c => c.Name).ToListAsync(ct);
        var aliasesByCatalogId = (await db.CatalogItemAliases
                .AsNoTracking()
                .Select(a => new { a.CatalogItemId, a.AliasName, a.NormalizedAlias })
                .ToListAsync(ct))
            .GroupBy(a => a.CatalogItemId)
            .ToDictionary(
                g => g.Key,
                g => g.Select(a => string.IsNullOrWhiteSpace(a.NormalizedAlias)
                    ? GeminiInvoiceScannerService.NormalizeArabic(a.AliasName)
                    : a.NormalizedAlias).ToList());
        var normQuery = GeminiInvoiceScannerService.NormalizeArabic(trimmed);
        var queryTokens = normQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        var scored = new List<CatalogSearchHit>();
        foreach (var item in all)
        {
            if (!string.IsNullOrEmpty(normBarcode) && !string.IsNullOrEmpty(item.Barcode) &&
                item.Barcode.Contains(normBarcode, StringComparison.OrdinalIgnoreCase))
            {
                scored.Add(new CatalogSearchHit(item, 95.0, "BarcodePartial"));
                continue;
            }

            var normName = string.IsNullOrWhiteSpace(item.NormalizedName)
                ? GeminiInvoiceScannerService.NormalizeArabic(item.Name)
                : item.NormalizedName;
            var itemAliases = aliasesByCatalogId.GetValueOrDefault(item.Id);

            if (normName.Contains(normQuery, StringComparison.Ordinal))
            {
                scored.Add(new CatalogSearchHit(item, 80.0, "ExactNormalized"));
            }
            else if (itemAliases != null && itemAliases.Any(al => al.Contains(normQuery, StringComparison.Ordinal)))
            {
                scored.Add(new CatalogSearchHit(item, 75.0, "Alias"));
            }
            else if (queryTokens.Length > 0 && queryTokens.All(t => normName.Contains(t, StringComparison.Ordinal)))
            {
                scored.Add(new CatalogSearchHit(item, 65.0, "AllTokens"));
            }
            else if (normQuery.Length >= 3)
            {
                int dist = LevenshteinDistance(normQuery, normName.Length > normQuery.Length + 6 ? normName[..Math.Min(normName.Length, normQuery.Length + 3)] : normName);
                int maxDist = normQuery.Length >= 6 ? 2 : 1;
                if (dist <= maxDist)
                    scored.Add(new CatalogSearchHit(item, 40.0 - dist * 5, "Fuzzy"));
            }
        }

        return scored
            .OrderByDescending(s => s.Score)
            .Take(maxResults)
            .ToList();
    }

    private static async Task<bool> IsFtsEmptyWithCatalogRowsAsync(BuffetDbContext db, CancellationToken ct)
    {
        var conn = db.Database.GetDbConnection();
        if (conn.State != ConnectionState.Open)
            await conn.OpenAsync(ct);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT (SELECT COUNT(1) FROM CatalogFts), (SELECT COUNT(1) FROM CatalogItems);";
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (await reader.ReadAsync(ct))
        {
            long ftsCount = reader.GetInt64(0);
            long catCount = reader.GetInt64(1);
            return ftsCount == 0 && catCount > 0;
        }
        return false;
    }

    private static async Task<List<(int Id, double Rank)>> QueryFtsIdsAsync(
        BuffetDbContext db,
        string rawQuery,
        int limit,
        CancellationToken ct)
    {
        var norm = GeminiInvoiceScannerService.NormalizeArabic(rawQuery);
        var bc = BarcodeService.NormalizeBarcode(rawQuery);
        var tokens = new List<string>();
        foreach (var tok in norm.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var clean = SanitizeFtsToken(tok);
            if (!string.IsNullOrEmpty(clean))
                tokens.Add($"\"{clean}\"*");
        }
        if (!string.IsNullOrEmpty(bc))
        {
            var cleanBc = SanitizeFtsToken(bc);
            if (!string.IsNullOrEmpty(cleanBc))
                tokens.Add($"\"{cleanBc}\"*");
        }

        if (tokens.Count == 0)
            return new List<(int, double)>();

        string matchExpr = string.Join(" OR ", tokens.Distinct());
        var conn = db.Database.GetDbConnection();
        if (conn.State != ConnectionState.Open)
            await conn.OpenAsync(ct);

        await using var cmd = conn.CreateCommand();
        cmd.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        cmd.CommandText = """
            SELECT CAST(CatalogItemId AS INTEGER), bm25(CatalogFts) AS score
            FROM CatalogFts
            WHERE CatalogFts MATCH $q
            ORDER BY score ASC
            LIMIT $lim;
            """;
        var pq = cmd.CreateParameter(); pq.ParameterName = "$q"; pq.Value = matchExpr; cmd.Parameters.Add(pq);
        var pl = cmd.CreateParameter(); pl.ParameterName = "$lim"; pl.Value = limit; cmd.Parameters.Add(pl);

        var result = new List<(int, double)>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            result.Add((reader.GetInt32(0), reader.GetDouble(1)));
        }
        return result;
    }

    private static string SanitizeFtsToken(string token) =>
        new(token.Where(ch => char.IsLetterOrDigit(ch)).ToArray());

    private static int LevenshteinDistance(string a, string b)
    {
        if (a.Length == 0) return b.Length;
        if (b.Length == 0) return a.Length;

        var prev = new int[b.Length + 1];
        var curr = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;

        for (int i = 1; i <= a.Length; i++)
        {
            curr[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                curr[j] = Math.Min(Math.Min(curr[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
            }
            Array.Copy(curr, prev, curr.Length);
        }
        return prev[b.Length];
    }
}
