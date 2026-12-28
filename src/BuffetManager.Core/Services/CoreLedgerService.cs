using BuffetManager.Core.Data;
using BuffetManager.Core.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace BuffetManager.Core.Services;

public sealed record CatalogImportLineInput(
    string ItemName,
    PricingMode PricingMode,
    int UnitsPerPack,
    decimal UnitCostPrice,
    decimal UnitSellPrice,
    int? CategoryId,
    int? MatchedCatalogItemId = null,
    string? Barcode = null);

public sealed record CatalogImportResult(
    int AddedCount,
    int UpdatedCount,
    int SkippedCount,
    IReadOnlyList<CatalogItem> LinkedItems);

/// <summary>
/// المحرك المحاسبي الأساسي للأرضية، الفواتير، التسويات، المرتجعات، وسداد الجمعية.
/// </summary>
public class CoreLedgerService
{
    private readonly BuffetDbContext _db;

    public CoreLedgerService(BuffetDbContext db)
    {
        _db = db;
    }

    public static void ComputeLineTotals(InvoiceLine line, InvoiceSourceType sourceType)
    {
        line.TotalCost = Math.Round(line.Quantity * line.UnitCostPrice, 2);

        if (sourceType == InvoiceSourceType.ExternalExpense || line.PricingMode == PricingMode.ConsumableZero)
        {
            line.PricingMode = PricingMode.ConsumableZero;
            line.UnitSellPrice = 0m;
            line.SellPricePerPack = 0m;
            line.TotalSellValue = 0m;
            line.LineProfit = 0m;
            return;
        }

        if (line.PricingMode == PricingMode.UnitBased)
        {
            var units = Math.Max(1, line.UnitsPerPack);
            line.UnitsPerPack = units;
            line.SellPricePerPack = Math.Round(units * line.UnitSellPrice, 2);
            line.TotalSellValue = Math.Round(line.Quantity * line.SellPricePerPack, 2);
        }
        else // DirectPrice
        {
            line.SellPricePerPack = Math.Round(line.UnitSellPrice, 2);
            line.TotalSellValue = Math.Round(line.Quantity * line.SellPricePerPack, 2);
        }

        line.LineProfit = line.TotalSellValue - line.TotalCost;
    }

    public static void ComputeInvoiceTotals(Invoice invoice)
    {
        foreach (var line in invoice.Lines)
        {
            ComputeLineTotals(line, invoice.SourceType);
        }

        invoice.TotalCost = invoice.Lines.Sum(l => l.TotalCost);
        invoice.TotalSellValue = invoice.SourceType == InvoiceSourceType.ExternalExpense
            ? 0m
            : invoice.Lines.Sum(l => l.TotalSellValue);
        invoice.ProfitMargin = invoice.SourceType == InvoiceSourceType.ExternalExpense
            ? 0m
            : invoice.TotalSellValue - invoice.TotalCost;
    }

    private async Task ExecuteInTransactionAsync(Func<Task> action)
    {
        if (_db.Database.CurrentTransaction != null || !_db.Database.IsRelational())
        {
            await action();
            return;
        }

        if (_db.Database.GetDbConnection() is SqliteConnection sqliteConn)
        {
            if (sqliteConn.State != System.Data.ConnectionState.Open)
                await sqliteConn.OpenAsync();
            await using var sqliteTx = sqliteConn.BeginTransaction(deferred: false);
            await _db.Database.UseTransactionAsync(sqliteTx);
            try
            {
                await action();
                await sqliteTx.CommitAsync();
            }
            finally
            {
                await _db.Database.UseTransactionAsync(null);
            }
            return;
        }

        await using var tx = await _db.Database.BeginTransactionAsync();
        await action();
        await tx.CommitAsync();
    }

    private async Task<T> ExecuteInTransactionAsync<T>(Func<Task<T>> action)
    {
        if (_db.Database.CurrentTransaction != null || !_db.Database.IsRelational())
            return await action();

        if (_db.Database.GetDbConnection() is SqliteConnection sqliteConn)
        {
            if (sqliteConn.State != System.Data.ConnectionState.Open)
                await sqliteConn.OpenAsync();
            await using var sqliteTx = sqliteConn.BeginTransaction(deferred: false);
            await _db.Database.UseTransactionAsync(sqliteTx);
            try
            {
                var res = await action();
                await sqliteTx.CommitAsync();
                return res;
            }
            finally
            {
                await _db.Database.UseTransactionAsync(null);
            }
        }

        await using var tx = await _db.Database.BeginTransactionAsync();
        var result = await action();
        await tx.CommitAsync();
        return result;
    }

    public async Task<TrainingCycle> GetOrCreateActiveCycleAsync()
    {
        var active = await _db.TrainingCycles
            .OrderByDescending(c => c.Id)
            .FirstOrDefaultAsync(c => !c.IsClosed);

        if (active != null) return active;

        var lastClosed = await _db.TrainingCycles
            .OrderByDescending(c => c.Id)
            .FirstOrDefaultAsync();

        var newCycle = new TrainingCycle
        {
            Name = $"دورة {DateTime.Today:yyyy-MM}",
            StartDate = DateTime.Today,
            OpeningFloor = lastClosed?.ActualClosingFloor ?? 0m,
            OpeningGameyaDebt = lastClosed != null
                ? await ComputeGameyaDebtAtCycleEndAsync(lastClosed.Id)
                : 0m,
            IsClosed = false
        };
        _db.TrainingCycles.Add(newCycle);
        try
        {
            await _db.SaveChangesAsync();
            return newCycle;
        }
        catch (DbUpdateException)
        {
            _db.Entry(newCycle).State = EntityState.Detached;
            return await _db.TrainingCycles
                .OrderByDescending(c => c.Id)
                .FirstOrDefaultAsync(c => !c.IsClosed)
                ?? throw new InvalidOperationException("تعذر إنشاء أو جلب الدورة النشطة.");
        }
    }

    public async Task<decimal> ComputeGameyaDebtAtCycleEndAsync(int cycleId)
    {
        var cycle = await _db.TrainingCycles.FindAsync(cycleId);
        if (cycle == null) return 0m;

        var invoicesCost = (await _db.Invoices
            .Where(i => i.CycleId == cycleId && i.SourceType == InvoiceSourceType.Gameya)
            .Select(i => i.TotalCost)
            .ToListAsync()).Sum();

        var returnsCost = (await _db.Returns
            .Where(r => r.CycleId == cycleId && r.SourceType == ReturnSourceType.Gameya)
            .Select(r => r.TotalCostReturned)
            .ToListAsync()).Sum();

        var payments = (await _db.GameyaPayments
            .Where(p => p.CycleId == cycleId)
            .Select(p => p.Amount)
            .ToListAsync()).Sum();

        return cycle.OpeningGameyaDebt + invoicesCost - returnsCost - payments;
    }

    public async Task<decimal> ComputeFloorBalanceAsync(int cycleId, DateTime? upToDateInclusive = null)
    {
        var cycle = await _db.TrainingCycles.FindAsync(cycleId)
            ?? throw new InvalidOperationException("الدورة غير موجودة.");

        var invQuery = _db.Invoices.Where(i => i.CycleId == cycleId && i.SourceType != InvoiceSourceType.ExternalExpense);
        var setQuery = _db.DailySettlements.Where(s => s.CycleId == cycleId);
        var retQuery = _db.Returns.Where(r => r.CycleId == cycleId);
        var audQuery = _db.InventoryAudits.Where(a => a.CycleId == cycleId && !a.IsDraft);

        if (upToDateInclusive.HasValue)
        {
            var end = upToDateInclusive.Value.Date;
            invQuery = invQuery.Where(i => i.InvoiceDate.Date <= end);
            setQuery = setQuery.Where(s => s.Date.Date <= end);
            retQuery = retQuery.Where(r => r.ReturnDate.Date <= end);
            audQuery = audQuery.Where(a => a.AuditDate.Date <= end);
        }

        var totalSellAdded = (await invQuery.Select(i => i.TotalSellValue).ToListAsync()).Sum();
        var totalSalesDeducted = (await setQuery.Select(s => s.FloorSalesDeducted).ToListAsync()).Sum();
        var totalReturnsDeducted = (await retQuery.Select(r => r.TotalSellReturned).ToListAsync()).Sum();
        var totalAuditVariance = (await audQuery.Select(a => a.Variance).ToListAsync()).Sum();

        return cycle.OpeningFloor + totalSellAdded - totalSalesDeducted - totalReturnsDeducted + totalAuditVariance;
    }

    private async Task EnsureCycleNotClosedAsync(int cycleId)
    {
        var isClosed = await _db.TrainingCycles
            .Where(c => c.Id == cycleId)
            .Select(c => (bool?)c.IsClosed)
            .FirstOrDefaultAsync();

        if (isClosed == null)
            throw new InvalidOperationException("الدورة التدريبية المحددة غير موجودة.");
        if (isClosed == true)
            throw new InvalidOperationException("لا يمكن إضافة أو تعديل أو حذف بيانات داخل دورة مغلقة.");
    }

    public async Task<Invoice?> FindPotentialDuplicateInvoiceAsync(
        int cycleId,
        DateTime invoiceDate,
        decimal totalCost,
        string? statementNumber,
        string? receiptNumber,
        int excludeInvoiceId = 0)
    {
        var day = invoiceDate.Date;
        var stmt = string.IsNullOrWhiteSpace(statementNumber) ? null : statementNumber.Trim();
        var rcpt = string.IsNullOrWhiteSpace(receiptNumber) ? null : receiptNumber.Trim();

        var candidates = await _db.Invoices
            .AsNoTracking()
            .Include(i => i.Supplier)
            .Where(i => i.CycleId == cycleId && i.Id != excludeInvoiceId)
            .OrderByDescending(i => i.Id)
            .ToListAsync();

        if (rcpt != null)
        {
            var byReceipt = candidates.FirstOrDefault(i =>
                string.Equals(i.ReceiptNumber?.Trim(), rcpt, StringComparison.OrdinalIgnoreCase));
            if (byReceipt != null) return byReceipt;
        }

        if (stmt != null)
        {
            var byStmt = candidates.FirstOrDefault(i =>
                i.InvoiceDate.Date == day &&
                string.Equals(i.StatementNumber?.Trim(), stmt, StringComparison.OrdinalIgnoreCase));
            if (byStmt != null) return byStmt;
        }

        if (totalCost > 0m)
        {
            var byDayAndCost = candidates.FirstOrDefault(i =>
                i.InvoiceDate.Date == day &&
                Math.Abs(i.TotalCost - totalCost) < 0.01m);
            if (byDayAndCost != null) return byDayAndCost;
        }

        return null;
    }

    public async Task LearnCatalogAliasAsync(int catalogItemId, string rawAliasName, string source = "ManualLink")
    {
        var trimmed = rawAliasName?.Trim() ?? string.Empty;
        if (trimmed.Length < 2 || trimmed.All(char.IsDigit)) return;

        var normAlias = GeminiInvoiceScannerService.NormalizeArabic(trimmed);
        if (normAlias.Length < 2) return;

        var item = await _db.CatalogItems.AsNoTracking().FirstOrDefaultAsync(c => c.Id == catalogItemId);
        if (item == null) return;

        var itemNorm = string.IsNullOrWhiteSpace(item.NormalizedName)
            ? GeminiInvoiceScannerService.NormalizeArabic(item.Name)
            : item.NormalizedName;

        if (string.Equals(normAlias, itemNorm, StringComparison.OrdinalIgnoreCase))
            return;

        var existing = await _db.CatalogItemAliases
            .FirstOrDefaultAsync(a => a.CatalogItemId == catalogItemId && a.NormalizedAlias == normAlias);

        if (existing != null)
        {
            existing.UsageCount++;
            existing.LastUsedAtUtc = DateTime.UtcNow;
            existing.AliasName = trimmed;
        }
        else
        {
            _db.CatalogItemAliases.Add(new CatalogItemAlias
            {
                CatalogItemId = catalogItemId,
                AliasName = trimmed,
                NormalizedAlias = normAlias,
                Source = source,
                UsageCount = 1,
                LastUsedAtUtc = DateTime.UtcNow
            });
        }

        await _db.SaveChangesAsync();
    }

    public async Task<Invoice> SaveInvoiceAsync(Invoice invoice, bool updateCatalogDefaults = true)
    {
        if (invoice.Lines == null || invoice.Lines.Count == 0)
            throw new InvalidOperationException("يجب أن تحتوي الفاتورة على بند واحد على الأقل.");
        if (invoice.Lines.Any(l => l.Quantity <= 0m || l.UnitCostPrice < 0m || l.UnitSellPrice < 0m))
            throw new InvalidOperationException("تأكد من صحة الكميات (> 0) وأسعار التكلفة والبيع (>= 0) لجميع البنود.");
        if (await _db.Suppliers.FindAsync(invoice.SupplierId) == null)
            throw new InvalidOperationException("المورد المحدد غير موجود.");

        await EnsureCycleNotClosedAsync(invoice.CycleId);

        return await ExecuteInTransactionAsync(async () =>
        {
            Invoice? existingInv = null;
            if (invoice.Id > 0)
            {
                existingInv = await _db.Invoices
                    .Include(i => i.Lines)
                    .FirstOrDefaultAsync(i => i.Id == invoice.Id)
                    ?? throw new InvalidOperationException("الفاتورة غير موجودة.");

                await EnsureCycleNotClosedAsync(existingInv.CycleId);
                if (existingInv.CycleId != invoice.CycleId)
                    throw new InvalidOperationException("لا يمكن نقل الفاتورة إلى دورة أخرى.");
            }

            ComputeInvoiceTotals(invoice);

            var priceHistoryPending = new List<CatalogPriceHistory>();
            var seenHistoryCatalogIds = new HashSet<int>();
            var existingHistories = await _db.CatalogPriceHistories
                .Where(h => invoice.Id > 0 && h.InvoiceId == invoice.Id)
                .ToListAsync();
            var hadHistoryCatalogIds = existingHistories.Select(h => h.CatalogItemId).ToHashSet();
            if (existingHistories.Count > 0)
                _db.CatalogPriceHistories.RemoveRange(existingHistories);

            if (invoice.SourceType != InvoiceSourceType.ExternalExpense)
            {
                List<CatalogItem>? cachedCatalog = null;
                foreach (var line in invoice.Lines)
                {
                    CatalogItem? resolvedCatalog = null;
                    if (line.CatalogItemId.HasValue)
                    {
                        resolvedCatalog = await _db.CatalogItems.FindAsync(line.CatalogItemId.Value);
                    }
                    else if (updateCatalogDefaults && !string.IsNullOrWhiteSpace(line.ItemName))
                    {
                        var normName = NormalizeCatalogKey(line.ItemName);
                        cachedCatalog ??= await _db.CatalogItems.ToListAsync();
                        resolvedCatalog = cachedCatalog
                            .Concat(_db.CatalogItems.Local)
                            .FirstOrDefault(c => NormalizeCatalogKey(c.Name) == normName);

                        if (resolvedCatalog == null)
                        {
                            var created = new CatalogItem
                            {
                                Name = line.ItemName.Trim(),
                                NormalizedName = normName,
                                PricingMode = line.PricingMode,
                                UnitsPerPack = line.UnitsPerPack,
                                DefaultCostPrice = line.UnitCostPrice,
                                DefaultUnitSellPrice = line.UnitSellPrice,
                                DefaultSellPrice = line.SellPricePerPack,
                                CategoryId = line.CategoryId,
                                SupplierId = invoice.SupplierId,
                                IsActive = true,
                                UpdatedAt = DateTime.Now
                            };
                            _db.CatalogItems.Add(created);
                            cachedCatalog.Add(created);
                            line.CatalogItem = created;
                            priceHistoryPending.Add(new CatalogPriceHistory
                            {
                                CatalogItem = created,
                                SupplierId = invoice.SupplierId,
                                RecordedAt = invoice.InvoiceDate,
                                CostPrice = line.UnitCostPrice,
                                UnitSellPrice = line.UnitSellPrice,
                                PackSellPrice = line.SellPricePerPack
                            });
                            continue;
                        }
                        line.CatalogItemId = resolvedCatalog.Id;
                    }

                    if (resolvedCatalog != null && resolvedCatalog.Id > 0)
                    {
                        bool priceChanged = resolvedCatalog.DefaultCostPrice != line.UnitCostPrice ||
                                            resolvedCatalog.DefaultSellPrice != line.SellPricePerPack;

                        if (updateCatalogDefaults)
                        {
                            var latestItemInvDate = await _db.InvoiceLines
                                .Where(l => l.CatalogItemId == resolvedCatalog.Id && l.Invoice != null && l.InvoiceId != invoice.Id)
                                .Select(l => (DateTime?)l.Invoice!.InvoiceDate)
                                .MaxAsync();
                            bool isLatestOrSameDay = !latestItemInvDate.HasValue || invoice.InvoiceDate.Date >= latestItemInvDate.Value.Date;
                            if (isLatestOrSameDay)
                            {
                                resolvedCatalog.PricingMode = line.PricingMode;
                                resolvedCatalog.UnitsPerPack = line.UnitsPerPack;
                                resolvedCatalog.DefaultCostPrice = line.UnitCostPrice;
                                resolvedCatalog.DefaultUnitSellPrice = line.UnitSellPrice;
                                resolvedCatalog.DefaultSellPrice = line.SellPricePerPack;
                                resolvedCatalog.UpdatedAt = DateTime.Now;
                            }
                            if (string.IsNullOrWhiteSpace(resolvedCatalog.NormalizedName))
                                resolvedCatalog.NormalizedName = GeminiInvoiceScannerService.NormalizeArabic(resolvedCatalog.Name);
                        }

                        bool shouldRecordHistory = seenHistoryCatalogIds.Add(resolvedCatalog.Id) &&
                            ((updateCatalogDefaults && (priceChanged || hadHistoryCatalogIds.Contains(resolvedCatalog.Id) ||
                                                        !await _db.CatalogPriceHistories.AnyAsync(h => h.CatalogItemId == resolvedCatalog.Id))) ||
                             (!updateCatalogDefaults && hadHistoryCatalogIds.Contains(resolvedCatalog.Id)));

                        if (shouldRecordHistory)
                        {
                            priceHistoryPending.Add(new CatalogPriceHistory
                            {
                                CatalogItemId = resolvedCatalog.Id,
                                SupplierId = invoice.SupplierId,
                                RecordedAt = invoice.InvoiceDate,
                                CostPrice = line.UnitCostPrice,
                                UnitSellPrice = line.UnitSellPrice,
                                PackSellPrice = line.SellPricePerPack
                            });
                        }
                    }
                    else if (resolvedCatalog != null && resolvedCatalog.Id == 0)
                    {
                        line.CatalogItem = resolvedCatalog;
                    }
                }
            }

            if (existingInv == null)
            {
                _db.Invoices.Add(invoice);
            }
            else
            {
                existingInv.SupplierId = invoice.SupplierId;
                existingInv.SourceType = invoice.SourceType;
                existingInv.ReceiptNumber = invoice.ReceiptNumber;
                existingInv.StatementNumber = invoice.StatementNumber;
                existingInv.InvoiceDate = invoice.InvoiceDate;
                existingInv.ImagePath = invoice.ImagePath;
                existingInv.Notes = invoice.Notes;

                var incomingLines = invoice.Lines.Select(l => new InvoiceLine
                {
                    CatalogItemId = l.CatalogItemId,
                    CatalogItem = l.CatalogItem,
                    ItemName = l.ItemName,
                    CategoryId = l.CategoryId,
                    Quantity = l.Quantity,
                    UnitCostPrice = l.UnitCostPrice,
                    TotalCost = l.TotalCost,
                    PricingMode = l.PricingMode,
                    UnitsPerPack = l.UnitsPerPack,
                    UnitSellPrice = l.UnitSellPrice,
                    SellPricePerPack = l.SellPricePerPack,
                    TotalSellValue = l.TotalSellValue,
                    LineProfit = l.LineProfit
                }).ToList();

                _db.InvoiceLines.RemoveRange(existingInv.Lines);
                existingInv.Lines = incomingLines;

                ComputeInvoiceTotals(existingInv);
                invoice = existingInv;
            }

            foreach (var ph in priceHistoryPending)
            {
                ph.Invoice = invoice;
                _db.CatalogPriceHistories.Add(ph);
            }

            bool catalogDirty = _db.ChangeTracker.Entries<CatalogItem>()
                .Any(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted);

            await _db.SaveChangesAsync();
            if (catalogDirty)
                await CatalogSearchService.InvalidateIndexAsync(_db);
            await RecalculateDailySettlementsAsync(invoice.CycleId);
            return invoice;
        });
    }

    public async Task DeleteInvoiceAsync(int invoiceId)
    {
        var inv = await _db.Invoices.FindAsync(invoiceId);
        if (inv == null) return;
        await EnsureCycleNotClosedAsync(inv.CycleId);

        var cycleId = inv.CycleId;
        await ExecuteInTransactionAsync(async () =>
        {
            _db.Invoices.Remove(inv);
            await _db.SaveChangesAsync();
            await RecalculateDailySettlementsAsync(cycleId);
        });
    }

    public async Task<DailySettlement> RecordDailySettlementAsync(int cycleId, DateTime date, decimal floorSalesDeducted, string? notes = null)
    {
        if (floorSalesDeducted < 0m)
            throw new InvalidOperationException("مبيعات اليوم المخصومة من الأرضية لا يمكن أن تكون سالبة.");

        await EnsureCycleNotClosedAsync(cycleId);
        var targetDate = date.Date;

        return await ExecuteInTransactionAsync(async () =>
        {
            var existing = await _db.DailySettlements
                .FirstOrDefaultAsync(s => s.CycleId == cycleId && s.Date == targetDate);

            if (existing == null)
            {
                existing = new DailySettlement
                {
                    CycleId = cycleId,
                    Date = targetDate,
                    FloorSalesDeducted = floorSalesDeducted,
                    Notes = notes,
                    CreatedAt = DateTime.Now
                };
                _db.DailySettlements.Add(existing);
            }
            else
            {
                existing.FloorSalesDeducted = floorSalesDeducted;
                existing.Notes = notes;
            }

            await _db.SaveChangesAsync();
            await RecalculateDailySettlementsAsync(cycleId);
            return existing;
        });
    }

    public async Task DeleteDailySettlementAsync(int settlementId)
    {
        var s = await _db.DailySettlements.FindAsync(settlementId);
        if (s == null) return;
        await EnsureCycleNotClosedAsync(s.CycleId);
        var cycleId = s.CycleId;
        await ExecuteInTransactionAsync(async () =>
        {
            _db.DailySettlements.Remove(s);
            await _db.SaveChangesAsync();
            await RecalculateDailySettlementsAsync(cycleId);
        });
    }

    public async Task RecalculateDailySettlementsAsync(int cycleId)
    {
        var cycle = await _db.TrainingCycles.FindAsync(cycleId);
        if (cycle == null) return;

        var settlements = await _db.DailySettlements
            .Where(s => s.CycleId == cycleId)
            .OrderBy(s => s.Date)
            .ToListAsync();

        var invoices = await _db.Invoices.Where(i => i.CycleId == cycleId).ToListAsync();
        var returns = await _db.Returns.Where(r => r.CycleId == cycleId).ToListAsync();
        var payments = await _db.GameyaPayments.Where(p => p.CycleId == cycleId).ToListAsync();
        var audits = await _db.InventoryAudits.Where(a => a.CycleId == cycleId && !a.IsDraft).ToListAsync();

        // Derived totals recalculation must not generate noisy per-row audit entries
        using (_db.BeginAuditSuppressedScope())
        {
            foreach (var s in settlements)
            {
                var day = s.Date.Date;
                s.ExternalImmediateCost = invoices
                    .Where(i => i.InvoiceDate.Date == day && i.SourceType == InvoiceSourceType.ExternalGoods)
                    .Sum(i => i.TotalCost);
                s.OperatingExpensesCost = invoices
                    .Where(i => i.InvoiceDate.Date == day && i.SourceType == InvoiceSourceType.ExternalExpense)
                    .Sum(i => i.TotalCost);

                var cashRefundsToday = returns
                    .Where(r => r.ReturnDate.Date == day && r.SourceType == ReturnSourceType.External)
                    .Sum(r => r.CashRefunded);

                s.NetCashCollected = s.FloorSalesDeducted - s.ExternalImmediateCost - s.OperatingExpensesCost + cashRefundsToday;
                s.FloorAddedToday = invoices
                    .Where(i => i.InvoiceDate.Date == day && i.SourceType != InvoiceSourceType.ExternalExpense)
                    .Sum(i => i.TotalSellValue);
                s.ReturnsDeductedToday = returns
                    .Where(r => r.ReturnDate.Date == day)
                    .Sum(r => r.TotalSellReturned);

                var totalAdded = invoices
                    .Where(i => i.InvoiceDate.Date <= day && i.SourceType != InvoiceSourceType.ExternalExpense)
                    .Sum(i => i.TotalSellValue);
                var totalSales = settlements
                    .Where(x => x.Date.Date <= day)
                    .Sum(x => x.FloorSalesDeducted);
                var totalRet = returns
                    .Where(r => r.ReturnDate.Date <= day)
                    .Sum(r => r.TotalSellReturned);
                var totalAudit = audits
                    .Where(a => a.AuditDate.Date <= day)
                    .Sum(a => a.Variance);

                s.FloorAfter = cycle.OpeningFloor + totalAdded - totalSales - totalRet + totalAudit;

                var gameyaCost = invoices
                    .Where(i => i.InvoiceDate.Date <= day && i.SourceType == InvoiceSourceType.Gameya)
                    .Sum(i => i.TotalCost);
                var gameyaRetCost = returns
                    .Where(r => r.ReturnDate.Date <= day && r.SourceType == ReturnSourceType.Gameya)
                    .Sum(r => r.TotalCostReturned);
                var gameyaPaid = payments
                    .Where(p => p.PaymentDate.Date <= day)
                    .Sum(p => p.Amount);

                s.GameyaDebtAfter = cycle.OpeningGameyaDebt + gameyaCost - gameyaRetCost - gameyaPaid;
            }

            await _db.SaveChangesAsync();
        }
    }

    public async Task<GameyaPayment> RecordGameyaPaymentAsync(GameyaPayment payment)
    {
        if (payment.Amount <= 0m)
            throw new InvalidOperationException("قيمة السداد للجمعية يجب أن تكون أكبر من صفر.");

        await EnsureCycleNotClosedAsync(payment.CycleId);
        return await ExecuteInTransactionAsync(async () =>
        {
            if (payment.Id == 0)
            {
                _db.GameyaPayments.Add(payment);
            }
            else
            {
                var existing = await _db.GameyaPayments.FindAsync(payment.Id)
                    ?? throw new InvalidOperationException("سجل السداد غير موجود.");
                await EnsureCycleNotClosedAsync(existing.CycleId);
                existing.PaymentDate = payment.PaymentDate;
                existing.Amount = payment.Amount;
                existing.ReceiptRef = payment.ReceiptRef;
                existing.PaidFromBuffetCash = payment.PaidFromBuffetCash;
                existing.Notes = payment.Notes;
                payment = existing;
            }

            await _db.SaveChangesAsync();
            await RecalculateDailySettlementsAsync(payment.CycleId);
            return payment;
        });
    }

    public async Task DeleteGameyaPaymentAsync(int paymentId)
    {
        var p = await _db.GameyaPayments.FindAsync(paymentId);
        if (p == null) return;
        await EnsureCycleNotClosedAsync(p.CycleId);
        var cycleId = p.CycleId;
        await ExecuteInTransactionAsync(async () =>
        {
            _db.GameyaPayments.Remove(p);
            await _db.SaveChangesAsync();
            await RecalculateDailySettlementsAsync(cycleId);
        });
    }

    public async Task<ReturnRecord> RecordReturnAsync(ReturnRecord record)
    {
        await EnsureCycleNotClosedAsync(record.CycleId);
        if (record.SupplierId.HasValue && await _db.Suppliers.FindAsync(record.SupplierId.Value) == null)
            throw new InvalidOperationException("المورد المحدد غير موجود.");
        if (record.OriginalInvoiceId.HasValue && await _db.Invoices.FindAsync(record.OriginalInvoiceId.Value) == null)
            throw new InvalidOperationException("الفاتورة الأصلية المحددة غير موجودة.");

        if (record.Lines.Any())
        {
            if (record.Lines.Any(l => l.Quantity <= 0m || l.UnitCostPrice < 0m || l.UnitSellPrice < 0m))
                throw new InvalidOperationException("تأكد من صحة الكميات (> 0) والأسعار (>= 0) لبنود المرتجع.");

            foreach (var line in record.Lines)
            {
                line.TotalCost = Math.Round(line.Quantity * line.UnitCostPrice, 2);
                line.TotalSellValue = Math.Round(line.Quantity * line.UnitSellPrice, 2);
            }
            record.TotalCostReturned = record.Lines.Sum(l => l.TotalCost);
            record.TotalSellReturned = record.Lines.Sum(l => l.TotalSellValue);
        }
        else if (record.TotalCostReturned <= 0m && record.TotalSellReturned <= 0m && record.CashRefunded <= 0m)
        {
            throw new InvalidOperationException("يجب إدخال قيمة موجبة أو بند واحد على الأقل في سجل المرتجع/الهالك.");
        }

        if (record.TotalCostReturned < 0m || record.TotalSellReturned < 0m || record.CashRefunded < 0m)
            throw new InvalidOperationException("قيم المرتجع والمبلغ المسترد لا يمكن أن تكون سالبة.");

        if (record.SourceType == ReturnSourceType.WasteOrDamage)
            record.CashRefunded = 0m;

        return await ExecuteInTransactionAsync(async () =>
        {
            if (record.Id == 0)
            {
                _db.Returns.Add(record);
            }
            else
            {
                var existing = await _db.Returns
                    .Include(r => r.Lines)
                    .FirstOrDefaultAsync(r => r.Id == record.Id)
                    ?? throw new InvalidOperationException("سجل المرتجع غير موجود.");
                await EnsureCycleNotClosedAsync(existing.CycleId);
                if (existing.CycleId != record.CycleId)
                    throw new InvalidOperationException("لا يمكن نقل المرتجع إلى دورة أخرى.");

                existing.SupplierId = record.SupplierId;
                existing.OriginalInvoiceId = record.OriginalInvoiceId;
                existing.SourceType = record.SourceType;
                existing.ReturnDate = record.ReturnDate;
                existing.Description = record.Description;
                existing.TotalCostReturned = record.TotalCostReturned;
                existing.TotalSellReturned = record.TotalSellReturned;
                existing.CashRefunded = record.CashRefunded;
                existing.Notes = record.Notes;

                var incomingReturnLines = record.Lines.Select(l => new ReturnLine
                {
                    CatalogItemId = l.CatalogItemId,
                    ItemName = l.ItemName,
                    Quantity = l.Quantity,
                    UnitCostPrice = l.UnitCostPrice,
                    TotalCost = l.TotalCost,
                    UnitSellPrice = l.UnitSellPrice,
                    TotalSellValue = l.TotalSellValue
                }).ToList();

                _db.ReturnLines.RemoveRange(existing.Lines);
                existing.Lines = incomingReturnLines;

                record = existing;
            }

            await _db.SaveChangesAsync();
            await RecalculateDailySettlementsAsync(record.CycleId);
            return record;
        });
    }

    public async Task DeleteReturnAsync(int returnId)
    {
        var r = await _db.Returns.FindAsync(returnId);
        if (r == null) return;
        await EnsureCycleNotClosedAsync(r.CycleId);
        var cycleId = r.CycleId;
        await ExecuteInTransactionAsync(async () =>
        {
            _db.Returns.Remove(r);
            await _db.SaveChangesAsync();
            await RecalculateDailySettlementsAsync(cycleId);
        });
    }

    public async Task<(InventoryAudit Audit, TrainingCycle NewCycle)> CloseCycleWithAuditAsync(
        int cycleId,
        decimal actualClosingFloor,
        string newCycleName,
        string? notes = null,
        IReadOnlyList<InventoryAuditLine>? auditLines = null)
    {
        if (actualClosingFloor < 0m)
            throw new InvalidOperationException("قيمة الجرد الفعلي لا يمكن أن تكون سالبة.");

        var (audit, nextCycle) = await ExecuteInTransactionAsync(async () =>
        {
            var cycle = await _db.TrainingCycles.FindAsync(cycleId)
                ?? throw new InvalidOperationException("الدورة غير موجودة.");
            if (cycle.IsClosed)
                throw new InvalidOperationException("الدورة مغلقة بالفعل.");

            var priorAuditsVariance = (await _db.InventoryAudits
                .Where(a => a.CycleId == cycleId && !a.IsDraft)
                .Select(a => a.Variance)
                .ToListAsync()).Sum();

            var draftAudits = await _db.InventoryAudits
                .Where(a => a.CycleId == cycleId && a.IsDraft)
                .ToListAsync();

            var expectedFloor = await ComputeFloorBalanceAsync(cycleId);
            var variance = actualClosingFloor - expectedFloor;

            InventoryAudit closingAudit;
            TrainingCycle createdNextCycle;
            using (_db.BeginAuditSuppressedScope())
            {
                if (draftAudits.Count > 0)
                    _db.InventoryAudits.RemoveRange(draftAudits);

                closingAudit = new InventoryAudit
                {
                    CycleId = cycleId,
                    AuditDate = DateTime.Today,
                    ExpectedFloor = expectedFloor,
                    ActualFloor = actualClosingFloor,
                    Variance = variance,
                    Notes = notes,
                    Lines = auditLines?.Select(l => new InventoryAuditLine
                    {
                        CatalogItemId = l.CatalogItemId,
                        ItemName = l.ItemName,
                        ExpectedQty = l.ExpectedQty,
                        ActualQty = l.ActualQty,
                        UnitCostValue = l.UnitCostValue,
                        UnitSellValue = l.UnitSellValue,
                        VarianceAmount = l.VarianceAmount
                    }).ToList() ?? new List<InventoryAuditLine>()
                };
                _db.InventoryAudits.Add(closingAudit);

                cycle.IsClosed = true;
                cycle.EndDate = DateTime.Today;
                cycle.ActualClosingFloor = actualClosingFloor;
                cycle.InventoryVariance = priorAuditsVariance + variance;
                cycle.Notes = string.IsNullOrWhiteSpace(notes) ? cycle.Notes : notes;

                var closingDebt = await ComputeGameyaDebtAtCycleEndAsync(cycleId);

                createdNextCycle = new TrainingCycle
                {
                    Name = string.IsNullOrWhiteSpace(newCycleName) ? $"دورة {DateTime.Today:yyyy-MM}" : newCycleName.Trim(),
                    StartDate = DateTime.Today,
                    OpeningFloor = actualClosingFloor,
                    OpeningGameyaDebt = closingDebt,
                    IsClosed = false
                };
                _db.TrainingCycles.Add(createdNextCycle);

                await _db.SaveChangesAsync();
                await RecalculateDailySettlementsAsync(cycleId);

                var auditSvc = new AuditLogService(_db);
                await auditSvc.RecordAsync(
                    AuditActionType.CloseCycle,
                    nameof(TrainingCycle),
                    cycle.Id,
                    cycle.Id,
                    $"تقفيل الدورة «{cycle.Name}» (المتوقع {expectedFloor:N2}، الفعلي {actualClosingFloor:N2}، الفرق {variance:N2} ج.م) وفتح «{createdNextCycle.Name}»",
                    newValues: new { cycle.Name, expectedFloor, actualClosingFloor, variance, totalCycleVariance = cycle.InventoryVariance, closingDebt, nextCycle = createdNextCycle.Name });
            }

            return (closingAudit, createdNextCycle);
        });

        // Automatic backup on cycle close when backed by a physical SQLite file
        try
        {
            var dataSource = _db.Database.GetDbConnection().DataSource;
            if (!string.IsNullOrWhiteSpace(dataSource) &&
                !dataSource.Equals(":memory:", StringComparison.OrdinalIgnoreCase) &&
                File.Exists(dataSource))
            {
                var settings = await _db.AppSettings.FirstOrDefaultAsync();
                var backupRes = BackupService.CreateBackupDetailed(
                    dataSource,
                    settings?.BackupFolderPath,
                    settings?.SecondaryBackupFolderPath,
                    settings?.BackupRetentionCount ?? 14);
                if (settings != null)
                {
                    using (_db.BeginAuditSuppressedScope())
                    {
                        BackupService.ApplyBackupOutcome(settings, backupRes);
                        await _db.SaveChangesAsync();
                    }
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.LogWarning("CoreLedgerService.CloseCycleBackup", "Automatic backup failed after closing cycle", ex);
        }

        return (audit, nextCycle);
    }

    public async Task<CatalogImportResult> ImportCatalogItemsAsync(
        IEnumerable<CatalogImportLineInput> lines,
        int? defaultCategoryId = null,
        bool updateExistingPrices = false)
    {
        var fallbackCategoryId = defaultCategoryId ?? await _db.ItemCategories
            .OrderBy(c => c.Id)
            .Select(c => (int?)c.Id)
            .FirstOrDefaultAsync();

        var existingItems = await _db.CatalogItems.ToListAsync();
        var byNormalizedName = new Dictionary<string, CatalogItem>(StringComparer.OrdinalIgnoreCase);
        var byId = new Dictionary<int, CatalogItem>();
        var byBarcode = new Dictionary<string, CatalogItem>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in existingItems)
        {
            byId[item.Id] = item;
            var key = NormalizeCatalogKey(item.Name);
            byNormalizedName.TryAdd(key, item);
            var normBc = BarcodeService.NormalizeBarcode(item.Barcode);
            if (!string.IsNullOrEmpty(normBc))
                byBarcode.TryAdd(normBc, item);
        }

        int added = 0;
        int updated = 0;
        int skipped = 0;
        var resolvedList = new List<CatalogItem>();

        foreach (var rawLine in lines)
        {
            var trimmedName = rawLine.ItemName?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(trimmedName))
                continue;

            var key = NormalizeCatalogKey(trimmedName);
            var normBarcode = BarcodeService.NormalizeBarcode(rawLine.Barcode);
            CatalogItem? target = null;
            if (rawLine.MatchedCatalogItemId.HasValue)
                byId.TryGetValue(rawLine.MatchedCatalogItemId.Value, out target);
            if (target == null && !string.IsNullOrEmpty(normBarcode))
                byBarcode.TryGetValue(normBarcode, out target);
            target ??= byNormalizedName.GetValueOrDefault(key);

            var units = Math.Max(1, rawLine.UnitsPerPack);
            var unitSell = rawLine.PricingMode == PricingMode.ConsumableZero ? 0m : Math.Max(0m, rawLine.UnitSellPrice);
            var packSell = rawLine.PricingMode switch
            {
                PricingMode.ConsumableZero => 0m,
                PricingMode.UnitBased => Math.Round(units * unitSell, 2),
                _ => Math.Round(unitSell, 2)
            };
            var unitCost = Math.Max(0m, rawLine.UnitCostPrice);

            if (target == null)
            {
                target = new CatalogItem
                {
                    Name = trimmedName,
                    NormalizedName = key,
                    Barcode = normBarcode,
                    PricingMode = rawLine.PricingMode,
                    UnitsPerPack = units,
                    DefaultCostPrice = unitCost,
                    DefaultUnitSellPrice = unitSell,
                    DefaultSellPrice = packSell,
                    CategoryId = rawLine.CategoryId ?? fallbackCategoryId,
                    IsActive = true,
                    UpdatedAt = DateTime.Now
                };
                _db.CatalogItems.Add(target);
                byNormalizedName[key] = target;
                if (!string.IsNullOrEmpty(normBarcode))
                    byBarcode[normBarcode] = target;
                added++;
            }
            else if (updateExistingPrices)
            {
                target.NormalizedName = NormalizeCatalogKey(target.Name);
                target.PricingMode = rawLine.PricingMode;
                target.UnitsPerPack = units;
                target.DefaultCostPrice = unitCost;
                target.DefaultUnitSellPrice = unitSell;
                target.DefaultSellPrice = packSell;
                if (!string.IsNullOrEmpty(normBarcode) && (!byBarcode.TryGetValue(normBarcode, out var conflict) || conflict == target))
                {
                    target.Barcode = normBarcode;
                    byBarcode[normBarcode] = target;
                }
                if (rawLine.CategoryId.HasValue)
                    target.CategoryId = rawLine.CategoryId;
                target.IsActive = true;
                target.UpdatedAt = DateTime.Now;
                updated++;
            }
            else
            {
                skipped++;
            }

            resolvedList.Add(target);
        }

        if (added > 0 || updated > 0)
        {
            await _db.SaveChangesAsync();
            await CatalogSearchService.InvalidateIndexAsync(_db);
        }

        return new CatalogImportResult(added, updated, skipped, resolvedList);
    }

    public async Task<CatalogItem?> FindCatalogItemByBarcodeAsync(string? rawBarcode)
    {
        var code = BarcodeService.NormalizeBarcode(rawBarcode);
        if (string.IsNullOrEmpty(code))
            return null;

        return await _db.CatalogItems
            .AsNoTracking()
            .Include(c => c.Category)
            .FirstOrDefaultAsync(c => c.Barcode == code);
    }

    public async Task<CatalogItem> BindCatalogBarcodeAsync(int catalogItemId, string? rawBarcode)
    {
        var item = await _db.CatalogItems.FindAsync(catalogItemId)
            ?? throw new InvalidOperationException("الصنف غير موجود في الكتالوج.");

        var normalized = BarcodeService.NormalizeBarcode(rawBarcode);
        if (!string.IsNullOrEmpty(normalized))
        {
            var conflict = await _db.CatalogItems
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.Barcode == normalized && c.Id != catalogItemId);
            if (conflict != null)
                throw new InvalidOperationException($"هذا الباركود مرتبط بالفعل بالصنف «{conflict.Name}».");
        }

        var oldBarcode = item.Barcode;
        item.Barcode = normalized;
        item.UpdatedAt = DateTime.Now;
        using (_db.BeginAuditSuppressedScope())
            await _db.SaveChangesAsync();
        await CatalogSearchService.InvalidateIndexAsync(_db);

        var auditSvc = new AuditLogService(_db);
        await auditSvc.RecordAsync(
            AuditActionType.Update,
            nameof(CatalogItem),
            item.Id,
            null,
            string.IsNullOrEmpty(normalized)
                ? $"إزالة باركود الصنف «{item.Name}»"
                : $"ربط باركود ({normalized}) بالصنف «{item.Name}»",
            oldValues: new { Barcode = oldBarcode },
            newValues: new { Barcode = normalized });

        return item;
    }

    private static string NormalizeCatalogKey(string name)
    {
        var norm = GeminiInvoiceScannerService.NormalizeArabic(name);
        return string.IsNullOrEmpty(norm) ? name.Trim() : norm;
    }
}
