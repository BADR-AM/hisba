using BuffetManager.Core.Data;
using BuffetManager.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace BuffetManager.Core.Services;

public class AccountingService
{
    private readonly BuffetDbContext _db;

    public AccountingService(BuffetDbContext db)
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
            line.LineProfit = -line.TotalCost;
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
        await _db.SaveChangesAsync();
        return newCycle;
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

    public async Task<Invoice> SaveInvoiceAsync(Invoice invoice, bool updateCatalogDefaults = true)
    {
        ComputeInvoiceTotals(invoice);

        if (updateCatalogDefaults && invoice.SourceType != InvoiceSourceType.ExternalExpense)
        {
            foreach (var line in invoice.Lines)
            {
                if (line.CatalogItemId.HasValue)
                {
                    var catItem = await _db.CatalogItems.FindAsync(line.CatalogItemId.Value);
                    if (catItem != null)
                    {
                        catItem.PricingMode = line.PricingMode;
                        catItem.UnitsPerPack = line.UnitsPerPack;
                        catItem.DefaultCostPrice = line.UnitCostPrice;
                        catItem.DefaultUnitSellPrice = line.UnitSellPrice;
                        catItem.DefaultSellPrice = line.SellPricePerPack;
                        catItem.UpdatedAt = DateTime.Now;
                    }
                }
                else if (!string.IsNullOrWhiteSpace(line.ItemName))
                {
                    var existing = await _db.CatalogItems
                        .FirstOrDefaultAsync(c => c.Name == line.ItemName.Trim());
                    if (existing == null)
                    {
                        var created = new CatalogItem
                        {
                            Name = line.ItemName.Trim(),
                            PricingMode = line.PricingMode,
                            UnitsPerPack = line.UnitsPerPack,
                            DefaultCostPrice = line.UnitCostPrice,
                            DefaultUnitSellPrice = line.UnitSellPrice,
                            DefaultSellPrice = line.SellPricePerPack,
                            CategoryId = line.CategoryId,
                            UpdatedAt = DateTime.Now
                        };
                        _db.CatalogItems.Add(created);
                        await _db.SaveChangesAsync();
                        line.CatalogItemId = created.Id;
                    }
                    else
                    {
                        line.CatalogItemId = existing.Id;
                    }
                }
            }
        }

        if (invoice.Id == 0)
        {
            _db.Invoices.Add(invoice);
        }
        else
        {
            var existingInv = await _db.Invoices
                .Include(i => i.Lines)
                .FirstOrDefaultAsync(i => i.Id == invoice.Id)
                ?? throw new InvalidOperationException("الفاتورة غير موجودة.");

            existingInv.SupplierId = invoice.SupplierId;
            existingInv.SourceType = invoice.SourceType;
            existingInv.ReceiptNumber = invoice.ReceiptNumber;
            existingInv.StatementNumber = invoice.StatementNumber;
            existingInv.InvoiceDate = invoice.InvoiceDate;
            existingInv.ImagePath = invoice.ImagePath;
            existingInv.Notes = invoice.Notes;

            _db.InvoiceLines.RemoveRange(existingInv.Lines);
            existingInv.Lines = invoice.Lines.Select(l => new InvoiceLine
            {
                CatalogItemId = l.CatalogItemId,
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

            ComputeInvoiceTotals(existingInv);
            invoice = existingInv;
        }

        await _db.SaveChangesAsync();
        await RecalculateDailySettlementsAsync(invoice.CycleId);
        return invoice;
    }

    public async Task DeleteInvoiceAsync(int invoiceId)
    {
        var inv = await _db.Invoices.FindAsync(invoiceId);
        if (inv == null) return;

        var cycleId = inv.CycleId;
        _db.Invoices.Remove(inv);
        await _db.SaveChangesAsync();
        await RecalculateDailySettlementsAsync(cycleId);
    }

    public async Task<DailySettlement> RecordDailySettlementAsync(int cycleId, DateTime date, decimal floorSalesDeducted, string? notes = null)
    {
        var targetDate = date.Date;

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
    }

    public async Task DeleteDailySettlementAsync(int settlementId)
    {
        var s = await _db.DailySettlements.FindAsync(settlementId);
        if (s == null) return;
        var cycleId = s.CycleId;
        _db.DailySettlements.Remove(s);
        await _db.SaveChangesAsync();
        await RecalculateDailySettlementsAsync(cycleId);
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

            // Running floor up to and including this day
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

    public async Task<GameyaPayment> RecordGameyaPaymentAsync(GameyaPayment payment)
    {
        if (payment.Id == 0)
            _db.GameyaPayments.Add(payment);
        else
            _db.GameyaPayments.Update(payment);

        await _db.SaveChangesAsync();
        await RecalculateDailySettlementsAsync(payment.CycleId);
        return payment;
    }

    public async Task DeleteGameyaPaymentAsync(int paymentId)
    {
        var p = await _db.GameyaPayments.FindAsync(paymentId);
        if (p == null) return;
        var cycleId = p.CycleId;
        _db.GameyaPayments.Remove(p);
        await _db.SaveChangesAsync();
        await RecalculateDailySettlementsAsync(cycleId);
    }

    public async Task<ReturnRecord> RecordReturnAsync(ReturnRecord record)
    {
        if (record.Lines.Any())
        {
            foreach (var line in record.Lines)
            {
                line.TotalCost = Math.Round(line.Quantity * line.UnitCostPrice, 2);
                line.TotalSellValue = Math.Round(line.Quantity * line.UnitSellPrice, 2);
            }
            record.TotalCostReturned = record.Lines.Sum(l => l.TotalCost);
            record.TotalSellReturned = record.Lines.Sum(l => l.TotalSellValue);
        }

        if (record.Id == 0)
            _db.Returns.Add(record);
        else
            _db.Returns.Update(record);

        await _db.SaveChangesAsync();
        await RecalculateDailySettlementsAsync(record.CycleId);
        return record;
    }

    public async Task DeleteReturnAsync(int returnId)
    {
        var r = await _db.Returns.FindAsync(returnId);
        if (r == null) return;
        var cycleId = r.CycleId;
        _db.Returns.Remove(r);
        await _db.SaveChangesAsync();
        await RecalculateDailySettlementsAsync(cycleId);
    }

    public async Task<(InventoryAudit Audit, TrainingCycle NewCycle)> CloseCycleWithAuditAsync(
        int cycleId,
        decimal actualClosingFloor,
        string newCycleName,
        string? notes = null)
    {
        var cycle = await _db.TrainingCycles.FindAsync(cycleId)
            ?? throw new InvalidOperationException("الدورة غير موجودة.");
        if (cycle.IsClosed)
            throw new InvalidOperationException("الدورة مغلقة بالفعل.");

        var expectedFloor = await ComputeFloorBalanceAsync(cycleId);
        var variance = actualClosingFloor - expectedFloor;

        var audit = new InventoryAudit
        {
            CycleId = cycleId,
            AuditDate = DateTime.Today,
            ExpectedFloor = expectedFloor,
            ActualFloor = actualClosingFloor,
            Variance = variance,
            Notes = notes
        };
        _db.InventoryAudits.Add(audit);

        cycle.IsClosed = true;
        cycle.EndDate = DateTime.Today;
        cycle.ActualClosingFloor = actualClosingFloor;
        cycle.InventoryVariance = variance;
        cycle.Notes = string.IsNullOrWhiteSpace(notes) ? cycle.Notes : notes;

        var closingDebt = await ComputeGameyaDebtAtCycleEndAsync(cycleId);

        var nextCycle = new TrainingCycle
        {
            Name = string.IsNullOrWhiteSpace(newCycleName) ? $"دورة {DateTime.Today:yyyy-MM}" : newCycleName.Trim(),
            StartDate = DateTime.Today,
            OpeningFloor = actualClosingFloor,
            OpeningGameyaDebt = closingDebt,
            IsClosed = false
        };
        _db.TrainingCycles.Add(nextCycle);

        await _db.SaveChangesAsync();
        await RecalculateDailySettlementsAsync(cycleId);

        // Automatic backup on cycle close when backed by a physical SQLite file
        try
        {
            var dataSource = _db.Database.GetDbConnection().DataSource;
            if (!string.IsNullOrWhiteSpace(dataSource) &&
                !dataSource.Equals(":memory:", StringComparison.OrdinalIgnoreCase) &&
                File.Exists(dataSource))
            {
                var settings = await _db.AppSettings.FirstOrDefaultAsync();
                BackupService.CreateBackup(
                    dataSource,
                    settings?.BackupFolderPath,
                    settings?.SecondaryBackupFolderPath,
                    settings?.BackupRetentionCount ?? 14);
                if (settings != null)
                {
                    settings.LastBackupAt = DateTime.Now;
                    await _db.SaveChangesAsync();
                }
            }
        }
        catch
        {
            // Backup failure must not roll back cycle closure
        }

        return (audit, nextCycle);
    }

    public async Task<CycleDashboardSummary> GetDashboardSummaryAsync(int cycleId, DateTime referenceDate)
    {
        var cycle = await _db.TrainingCycles.FindAsync(cycleId)
            ?? throw new InvalidOperationException("الدورة غير موجودة.");

        var day = referenceDate.Date;
        var monthStart = new DateTime(day.Year, day.Month, 1);
        var monthEnd = monthStart.AddMonths(1).AddDays(-1);

        var currentFloor = await ComputeFloorBalanceAsync(cycleId);
        var currentDebt = await ComputeGameyaDebtAtCycleEndAsync(cycleId);

        var dayInvoices = await _db.Invoices
            .Where(i => i.CycleId == cycleId && i.InvoiceDate.Date == day)
            .ToListAsync();
        var daySettlement = await _db.DailySettlements
            .FirstOrDefaultAsync(s => s.CycleId == cycleId && s.Date == day);

        var todayExtCost = dayInvoices.Where(i => i.SourceType == InvoiceSourceType.ExternalGoods).Sum(i => i.TotalCost);
        var todayOpExp = dayInvoices.Where(i => i.SourceType == InvoiceSourceType.ExternalExpense).Sum(i => i.TotalCost);
        var todaySales = daySettlement?.FloorSalesDeducted ?? 0m;
        var todayRefunds = (await _db.Returns
            .Where(r => r.CycleId == cycleId && r.ReturnDate.Date == day && r.SourceType == ReturnSourceType.External)
            .Select(r => r.CashRefunded)
            .ToListAsync()).Sum();

        var monthProfitReport = await GetGeneralProfitReportAsync(cycleId, monthStart, monthEnd, $"{day:yyyy-MM}");
        var cycleProfitReport = await GetGeneralProfitReportAsync(cycleId, cycle.StartDate, DateTime.MaxValue, cycle.Name);

        var monthSettlements = await _db.DailySettlements
            .Where(s => s.CycleId == cycleId && s.Date >= monthStart && s.Date <= monthEnd)
            .ToListAsync();

        var cycleSettlements = await _db.DailySettlements
            .Where(s => s.CycleId == cycleId)
            .ToListAsync();

        var totalPaidFromCash = (await _db.GameyaPayments
            .Where(p => p.CycleId == cycleId && p.PaidFromBuffetCash)
            .Select(p => p.Amount)
            .ToListAsync()).Sum();

        return new CycleDashboardSummary
        {
            CycleId = cycle.Id,
            CycleName = cycle.Name,
            StartDate = cycle.StartDate,
            IsClosed = cycle.IsClosed,
            OpeningFloor = cycle.OpeningFloor,
            CurrentFloor = currentFloor,
            OpeningGameyaDebt = cycle.OpeningGameyaDebt,
            CurrentGameyaDebt = currentDebt,

            TodaySalesDeducted = todaySales,
            TodayExternalImmediateCost = todayExtCost,
            TodayOperatingExpenses = todayOpExp,
            TodayNetCashCollected = daySettlement != null
                ? daySettlement.NetCashCollected
                : (todaySales - todayExtCost - todayOpExp + todayRefunds),
            TodayFloorAdded = dayInvoices.Where(i => i.SourceType != InvoiceSourceType.ExternalExpense).Sum(i => i.TotalSellValue),
            TodayInvoicesProfit = dayInvoices.Where(i => i.SourceType != InvoiceSourceType.ExternalExpense).Sum(i => i.ProfitMargin),

            MonthSalesDeducted = monthSettlements.Sum(s => s.FloorSalesDeducted),
            MonthExternalImmediateCost = monthProfitReport.ExternalGoodsCost + monthProfitReport.OperatingExpensesCost,
            MonthNetCashCollected = monthProfitReport.TotalNetCashCollected,
            MonthInvoicesProfit = monthProfitReport.GrossInvoicesProfit,
            MonthOperatingExpenses = monthProfitReport.OperatingExpensesCost,
            MonthNetRealProfit = monthProfitReport.NetAccountingProfit,

            TotalCycleSalesDeducted = cycleSettlements.Sum(s => s.FloorSalesDeducted),
            TotalCycleNetCashCollected = cycleProfitReport.TotalNetCashCollected,
            TotalCycleGameyaPaid = totalPaidFromCash,
            TotalCycleNetRealProfit = cycleProfitReport.NetAccountingProfit
        };
    }

    public async Task<MonthlyDailyRevenueReport> GetMonthlyDailyRevenueReportAsync(int cycleId, int year, int month)
    {
        var cycle = await _db.TrainingCycles.FindAsync(cycleId)
            ?? throw new InvalidOperationException("الدورة غير موجودة.");

        var start = new DateTime(year, month, 1);
        var end = start.AddMonths(1).AddDays(-1);

        var invoices = await _db.Invoices
            .Where(i => i.CycleId == cycleId && i.InvoiceDate.Date <= end)
            .ToListAsync();
        var settlements = await _db.DailySettlements
            .Where(s => s.CycleId == cycleId && s.Date <= end)
            .ToListAsync();
        var returns = await _db.Returns
            .Where(r => r.CycleId == cycleId && r.ReturnDate.Date <= end)
            .ToListAsync();
        var payments = await _db.GameyaPayments
            .Where(p => p.CycleId == cycleId && p.PaymentDate.Date <= end)
            .ToListAsync();
        var audits = await _db.InventoryAudits
            .Where(a => a.CycleId == cycleId && !a.IsDraft && a.AuditDate.Date <= end)
            .ToListAsync();

        var activeDates = new SortedSet<DateTime>();
        foreach (var d in invoices.Where(i => i.InvoiceDate.Date >= start).Select(i => i.InvoiceDate.Date)) activeDates.Add(d);
        foreach (var d in settlements.Where(s => s.Date >= start).Select(s => s.Date.Date)) activeDates.Add(d);
        foreach (var d in returns.Where(r => r.ReturnDate.Date >= start).Select(r => r.ReturnDate.Date)) activeDates.Add(d);
        foreach (var d in payments.Where(p => p.PaymentDate.Date >= start).Select(p => p.PaymentDate.Date)) activeDates.Add(d);

        var rows = new List<DailyRevenueReportRow>();
        foreach (var day in activeDates)
        {
            var gCost = invoices.Where(i => i.InvoiceDate.Date == day && i.SourceType == InvoiceSourceType.Gameya).Sum(i => i.TotalCost);
            var gSell = invoices.Where(i => i.InvoiceDate.Date == day && i.SourceType == InvoiceSourceType.Gameya).Sum(i => i.TotalSellValue);
            var eCost = invoices.Where(i => i.InvoiceDate.Date == day && i.SourceType == InvoiceSourceType.ExternalGoods).Sum(i => i.TotalCost);
            var eSell = invoices.Where(i => i.InvoiceDate.Date == day && i.SourceType == InvoiceSourceType.ExternalGoods).Sum(i => i.TotalSellValue);
            var opExp = invoices.Where(i => i.InvoiceDate.Date == day && i.SourceType == InvoiceSourceType.ExternalExpense).Sum(i => i.TotalCost);

            var retSell = returns.Where(r => r.ReturnDate.Date == day).Sum(r => r.TotalSellReturned);
            var cashRef = returns.Where(r => r.ReturnDate.Date == day && r.SourceType == ReturnSourceType.External).Sum(r => r.CashRefunded);
            var settlement = settlements.FirstOrDefault(s => s.Date.Date == day);
            var salesDeducted = settlement?.FloorSalesDeducted ?? 0m;
            var paidToday = payments.Where(p => p.PaymentDate.Date == day).Sum(p => p.Amount);

            var floorEnd = cycle.OpeningFloor
                + invoices.Where(i => i.InvoiceDate.Date <= day && i.SourceType != InvoiceSourceType.ExternalExpense).Sum(i => i.TotalSellValue)
                - settlements.Where(s => s.Date.Date <= day).Sum(s => s.FloorSalesDeducted)
                - returns.Where(r => r.ReturnDate.Date <= day).Sum(r => r.TotalSellReturned)
                + audits.Where(a => a.AuditDate.Date <= day).Sum(a => a.Variance);

            var debtEnd = cycle.OpeningGameyaDebt
                + invoices.Where(i => i.InvoiceDate.Date <= day && i.SourceType == InvoiceSourceType.Gameya).Sum(i => i.TotalCost)
                - returns.Where(r => r.ReturnDate.Date <= day && r.SourceType == ReturnSourceType.Gameya).Sum(r => r.TotalCostReturned)
                - payments.Where(p => p.PaymentDate.Date <= day).Sum(p => p.Amount);

            rows.Add(new DailyRevenueReportRow
            {
                Date = day,
                GameyaInvoicesCost = gCost,
                GameyaInvoicesSell = gSell,
                ExternalGoodsCost = eCost,
                ExternalGoodsSell = eSell,
                OperatingExpenses = opExp,
                TotalFloorAdded = gSell + eSell,
                ReturnsSellDeducted = retSell,
                CashRefunded = cashRef,
                FloorSalesDeducted = salesDeducted,
                NetCashCollected = salesDeducted - eCost - opExp + cashRef,
                GameyaPaymentsMade = paidToday,
                FloorEndOfDay = floorEnd,
                GameyaDebtEndOfDay = debtEnd,
                HasSettlementEntry = settlement != null
            });
        }

        return new MonthlyDailyRevenueReport
        {
            CycleId = cycle.Id,
            CycleName = cycle.Name,
            Year = year,
            Month = month,
            MonthLabel = $"{year}-{month:D2}",
            Rows = rows
        };
    }

    public async Task<GeneralProfitReport> GetGeneralProfitReportAsync(
        int cycleId,
        DateTime fromDate,
        DateTime toDate,
        string periodLabel)
    {
        var cycle = await _db.TrainingCycles.FindAsync(cycleId)
            ?? throw new InvalidOperationException("الدورة غير موجودة.");

        var from = fromDate.Date;
        var to = toDate.Date;

        var invoices = await _db.Invoices
            .Include(i => i.Lines)
            .ThenInclude(l => l.Category)
            .Where(i => i.CycleId == cycleId && i.InvoiceDate.Date >= from && i.InvoiceDate.Date <= to)
            .ToListAsync();

        var returns = await _db.Returns
            .Where(r => r.CycleId == cycleId && r.ReturnDate.Date >= from && r.ReturnDate.Date <= to)
            .ToListAsync();

        var settlements = await _db.DailySettlements
            .Where(s => s.CycleId == cycleId && s.Date.Date >= from && s.Date.Date <= to)
            .ToListAsync();

        var payments = await _db.GameyaPayments
            .Where(p => p.CycleId == cycleId && p.PaymentDate.Date >= from && p.PaymentDate.Date <= to)
            .ToListAsync();

        var audits = await _db.InventoryAudits
            .Where(a => a.CycleId == cycleId && !a.IsDraft && a.AuditDate.Date >= from && a.AuditDate.Date <= to)
            .ToListAsync();

        var dayBefore = from.AddDays(-1);
        var startFloor = dayBefore < cycle.StartDate.Date
            ? cycle.OpeningFloor
            : await ComputeFloorBalanceAsync(cycleId, dayBefore);
        var endFloor = await ComputeFloorBalanceAsync(cycleId, to == DateTime.MaxValue.Date ? null : to);

        var gameyaInvs = invoices.Where(i => i.SourceType == InvoiceSourceType.Gameya).ToList();
        var extGoodsInvs = invoices.Where(i => i.SourceType == InvoiceSourceType.ExternalGoods).ToList();
        var opExpInvs = invoices.Where(i => i.SourceType == InvoiceSourceType.ExternalExpense).ToList();

        var allGoodsLines = invoices
            .Where(i => i.SourceType != InvoiceSourceType.ExternalExpense)
            .SelectMany(i => i.Lines)
            .ToList();

        var consumablesCost = allGoodsLines
            .Where(l => l.PricingMode == PricingMode.ConsumableZero)
            .Sum(l => l.TotalCost);

        var totalSalesDeducted = settlements.Sum(s => s.FloorSalesDeducted);
        var totalExtPaid = extGoodsInvs.Sum(i => i.TotalCost) + opExpInvs.Sum(i => i.TotalCost);
        var extCashRefunds = returns.Where(r => r.SourceType == ReturnSourceType.External).Sum(r => r.CashRefunded);
        var totalNetCash = totalSalesDeducted - totalExtPaid + extCashRefunds;

        // Category breakdown (including Drink Groups like ركن الشاي وركن الإندومي)
        var categoryGroups = allGoodsLines
            .GroupBy(l => new
            {
                Name = l.Category?.Name ?? "أصناف غير مصنفة",
                IsGroup = l.Category?.IsProfitGroup ?? false
            })
            .Select(g => new CategoryProfitRow
            {
                CategoryName = g.Key.Name,
                IsProfitGroup = g.Key.IsGroup,
                GoodsCost = g.Where(l => l.PricingMode != PricingMode.ConsumableZero).Sum(l => l.TotalCost),
                ConsumablesCost = g.Where(l => l.PricingMode == PricingMode.ConsumableZero).Sum(l => l.TotalCost),
                TotalSellValue = g.Sum(l => l.TotalSellValue)
            })
            .OrderByDescending(c => c.NetProfit)
            .ToList();

        return new GeneralProfitReport
        {
            CycleId = cycle.Id,
            CycleName = cycle.Name,
            PeriodLabel = periodLabel,
            FromDate = from,
            ToDate = to,
            GameyaCost = gameyaInvs.Sum(i => i.TotalCost),
            GameyaSell = gameyaInvs.Sum(i => i.TotalSellValue),
            ExternalGoodsCost = extGoodsInvs.Sum(i => i.TotalCost),
            ExternalGoodsSell = extGoodsInvs.Sum(i => i.TotalSellValue),
            ConsumablesCostIncluded = consumablesCost,

            GameyaReturnsCost = returns.Where(r => r.SourceType == ReturnSourceType.Gameya).Sum(r => r.TotalCostReturned),
            GameyaReturnsSell = returns.Where(r => r.SourceType == ReturnSourceType.Gameya).Sum(r => r.TotalSellReturned),
            ExternalReturnsCost = returns.Where(r => r.SourceType == ReturnSourceType.External).Sum(r => r.TotalCostReturned),
            ExternalReturnsSell = returns.Where(r => r.SourceType == ReturnSourceType.External).Sum(r => r.TotalSellReturned),
            ExternalReturnsCashRefunded = extCashRefunds,
            WasteSellLoss = returns.Where(r => r.SourceType == ReturnSourceType.WasteOrDamage).Sum(r => r.TotalSellReturned),

            OperatingExpensesCost = opExpInvs.Sum(i => i.TotalCost),
            InventoryAuditVariance = audits.Sum(a => a.Variance),

            PeriodStartFloor = startFloor,
            PeriodEndFloor = endFloor,
            TotalDailySalesDeducted = totalSalesDeducted,
            TotalExternalImmediatePaid = totalExtPaid,
            TotalNetCashCollected = totalNetCash,
            TotalGameyaPaid = payments.Sum(p => p.Amount),
            CategoryBreakdown = categoryGroups
        };
    }

    public async Task<GameyaStatementReport> GetGameyaStatementAsync(int cycleId, DateTime? fromDate = null, DateTime? toDate = null)
    {
        var cycle = await _db.TrainingCycles.FindAsync(cycleId)
            ?? throw new InvalidOperationException("الدورة غير موجودة.");

        var invoices = await _db.Invoices
            .Where(i => i.CycleId == cycleId && i.SourceType == InvoiceSourceType.Gameya)
            .ToListAsync();
        var returns = await _db.Returns
            .Where(r => r.CycleId == cycleId && r.SourceType == ReturnSourceType.Gameya)
            .ToListAsync();
        var payments = await _db.GameyaPayments
            .Where(p => p.CycleId == cycleId)
            .ToListAsync();

        var events = new List<(DateTime Date, int Order, string Type, string Ref, decimal Debit, decimal Credit, string? Notes)>();

        foreach (var inv in invoices)
        {
            var refStr = string.IsNullOrWhiteSpace(inv.StatementNumber)
                ? $"فاتورة #{inv.Id}"
                : $"بيان {inv.StatementNumber}" + (string.IsNullOrWhiteSpace(inv.ReceiptNumber) ? "" : $" / إيصال {inv.ReceiptNumber}");
            events.Add((inv.InvoiceDate.Date, 1, "فاتورة جمعية", refStr, inv.TotalCost, 0m, inv.Notes));
        }

        foreach (var ret in returns)
        {
            events.Add((ret.ReturnDate.Date, 2, "مرتجع للجمعية", ret.Description, 0m, ret.TotalCostReturned, ret.Notes));
        }

        foreach (var pay in payments)
        {
            events.Add((pay.PaymentDate.Date, 3, "دفعة سداد آجل", pay.ReceiptRef ?? $"سداد #{pay.Id}", 0m, pay.Amount, pay.Notes));
        }

        var ordered = events.OrderBy(e => e.Date).ThenBy(e => e.Order).ToList();

        decimal running = cycle.OpeningGameyaDebt;
        var rows = new List<GameyaStatementRow>();
        decimal totalInvDebit = 0m, totalRetCredit = 0m, totalPayCredit = 0m;
        decimal openingInPeriod = running;
        bool periodStarted = !fromDate.HasValue;

        foreach (var ev in ordered)
        {
            var before = running;
            running = running + ev.Debit - ev.Credit;

            if (fromDate.HasValue && ev.Date < fromDate.Value.Date)
            {
                openingInPeriod = running;
                continue;
            }
            if (!periodStarted)
            {
                openingInPeriod = before;
                periodStarted = true;
            }
            if (toDate.HasValue && ev.Date > toDate.Value.Date)
            {
                break;
            }

            if (ev.Order == 1) totalInvDebit += ev.Debit;
            else if (ev.Order == 2) totalRetCredit += ev.Credit;
            else totalPayCredit += ev.Credit;

            rows.Add(new GameyaStatementRow
            {
                Date = ev.Date,
                TransactionType = ev.Type,
                Reference = ev.Ref,
                BalanceBefore = before,
                DebitAdded = ev.Debit,
                CreditDeducted = ev.Credit,
                BalanceAfter = running,
                Notes = ev.Notes
            });
        }

        return new GameyaStatementReport
        {
            CycleId = cycle.Id,
            CycleName = cycle.Name,
            OpeningDebt = fromDate.HasValue ? openingInPeriod : cycle.OpeningGameyaDebt,
            TotalInvoicesDebit = totalInvDebit,
            TotalReturnsCredit = totalRetCredit,
            TotalPaymentsCredit = totalPayCredit,
            ClosingDebt = rows.Any() ? rows.Last().BalanceAfter : (fromDate.HasValue ? openingInPeriod : cycle.OpeningGameyaDebt),
            Rows = rows
        };
    }

    public async Task<List<DashboardAlert>> GetActiveAlertsAsync(int activeCycleId)
    {
        var alerts = new List<DashboardAlert>();
        var cycle = await _db.TrainingCycles.FindAsync(activeCycleId);
        var settings = await _db.AppSettings.AsNoTracking().FirstOrDefaultAsync();

        // 1. صندوق الموبايل وطابور الفواتير المعلقة
        var pendingInboxCount = await _db.MobileInboxItems.CountAsync(m => !m.IsProcessed);
        if (pendingInboxCount > 0)
        {
            alerts.Add(new DashboardAlert
            {
                Severity = pendingInboxCount >= 3 ? AlertSeverity.Warning : AlertSeverity.Info,
                Title = $"صندوق الموبايل: {pendingInboxCount} عنصر بانتظار المراجعة",
                Description = "توجد صور فواتير أو إشعارات مرسلة من جوال الكاشير لم تُعتمد في الحسابات بعد.",
                ActionLabel = "فتح صندوق الوارد",
                TargetViewKey = "Invoices",
                NavigationParameter = "MobileInbox"
            });
        }

        var pendingScanCount = await _db.PendingScanJobs.CountAsync(j =>
            j.Status == PendingScanStatus.Queued ||
            j.Status == PendingScanStatus.Failed ||
            j.Status == PendingScanStatus.NeedsReview);
        if (pendingScanCount > 0)
        {
            alerts.Add(new DashboardAlert
            {
                Severity = AlertSeverity.Info,
                Title = $"طابور الذكاء الاصطناعي: {pendingScanCount} فاتورة قيد الانتظار/المراجعة",
                Description = "توجد فواتير ممسوحة ضوئياً بانتظار المراجعة أو إعادة المعالجة عند توفر الإنترنت.",
                ActionLabel = "مراجعة الطابور",
                TargetViewKey = "Invoices",
                NavigationParameter = "ScanQueue"
            });
        }

        if (cycle != null)
        {
            // 2. تسويات ليلية مفقودة خلال أيام التشغيل المنقضية من الدورة النشطة
            var yesterday = DateTime.Today.AddDays(-1);
            var startDate = cycle.StartDate.Date;
            if (startDate <= yesterday)
            {
                var settledDates = (await _db.DailySettlements
                    .Where(s => s.CycleId == activeCycleId && s.Date >= startDate && s.Date <= yesterday)
                    .Select(s => s.Date)
                    .ToListAsync())
                    .Select(d => d.Date)
                    .ToHashSet();

                int missingDays = 0;
                for (var d = startDate; d <= yesterday; d = d.AddDays(1))
                {
                    if (!settledDates.Contains(d))
                        missingDays++;
                }

                if (missingDays > 0)
                {
                    alerts.Add(new DashboardAlert
                    {
                        Severity = missingDays >= 3 ? AlertSeverity.Critical : AlertSeverity.Warning,
                        Title = missingDays == 1
                            ? "تسوية ليلية مفقودة ليوم واحد"
                            : $"توجد {missingDays} أيام تشغيل بدون تسوية ليلية",
                        Description = "لم يتم تسجيل «التقفيل الليلي - التنزيل» للأيام المنقضية من الدورة النشطة.",
                        ActionLabel = "تسجيل التقفيل الليلي",
                        TargetViewKey = "DailySettlement",
                        NavigationParameter = "FocusInput"
                    });
                }
            }

            // 3. ارتفاع نسبة الهالك والتالف عن الحد المسموح
            var wasteThreshold = settings?.WasteAlertThresholdPercent > 0 ? settings.WasteAlertThresholdPercent : 5m;
            var purchaseCosts = await _db.Invoices
                .Where(i => i.CycleId == activeCycleId && i.SourceType != InvoiceSourceType.ExternalExpense)
                .Select(i => i.TotalCost)
                .ToListAsync();
            var totalPurchasesCost = purchaseCosts.Sum();

            var wasteEntries = await _db.Returns
                .Where(r => r.CycleId == activeCycleId && r.SourceType == ReturnSourceType.WasteOrDamage)
                .Select(r => new { r.TotalCostReturned, r.TotalSellReturned })
                .ToListAsync();
            var totalWasteAmount = wasteEntries.Sum(w => w.TotalCostReturned > 0 ? w.TotalCostReturned : w.TotalSellReturned);

            if (totalWasteAmount > 0m)
            {
                decimal wasteRatio = totalPurchasesCost > 0m
                    ? Math.Round((totalWasteAmount / totalPurchasesCost) * 100m, 2)
                    : 100m;

                if (wasteRatio >= wasteThreshold)
                {
                    alerts.Add(new DashboardAlert
                    {
                        Severity = wasteRatio >= wasteThreshold * 2m ? AlertSeverity.Critical : AlertSeverity.Warning,
                        Title = $"ارتفاع نسبة الهالك والتالف ({wasteRatio:N1}%)",
                        Description = $"تجاوز إجمالي الهالك ({totalWasteAmount:N2} ج.م) الحد التنبيهي المحدد ({wasteThreshold:N1}% من المشتريات).",
                        ActionLabel = "مراجعة المرتجعات والهالك",
                        TargetViewKey = "ReturnsAndPayments",
                        NavigationParameter = "WasteReturns"
                    });
                }
            }

            // 4. تجاوز سقف مديونية الجمعية الآجل
            var debtLimit = settings?.GameyaDebtAlertLimit ?? 100_000m;
            if (debtLimit > 0m)
            {
                var currentDebt = await ComputeGameyaDebtAtCycleEndAsync(activeCycleId);
                if (currentDebt > debtLimit)
                {
                    alerts.Add(new DashboardAlert
                    {
                        Severity = currentDebt >= debtLimit * 1.25m ? AlertSeverity.Critical : AlertSeverity.Warning,
                        Title = $"استحقاق الجمعية تجاوز السقف ({currentDebt:N2} ج.م)",
                        Description = $"تجاوز صافي مديونية الجمعية الآجل الحد التنبيهي ({debtLimit:N2} ج.م). يُنصح بتسجيل دفعة سداد.",
                        ActionLabel = "سداد الجمعية",
                        TargetViewKey = "ReturnsAndPayments",
                        NavigationParameter = "GameyaSettlement"
                    });
                }
            }
        }

        return alerts;
    }

    public async Task<CycleComparisonReport> CompareCyclesAsync(IReadOnlyList<int> cycleIds)
    {
        if (cycleIds == null || cycleIds.Count == 0)
            return new CycleComparisonReport();

        var distinctIds = cycleIds.Distinct().ToList();
        var cycles = await _db.TrainingCycles
            .Where(c => distinctIds.Contains(c.Id))
            .OrderBy(c => c.StartDate)
            .ThenBy(c => c.Id)
            .ToListAsync();

        if (cycles.Count == 0)
            return new CycleComparisonReport();

        var report = new CycleComparisonReport
        {
            ReferenceCycleName = cycles[0].Name
        };

        CycleComparisonDto? baseline = null;
        var baselineCategoryProfit = new Dictionary<string, decimal>(StringComparer.Ordinal);
        var wasteItems = new List<HighWasteItemSummaryDto>();

        foreach (var cycle in cycles)
        {
            var effectiveEnd = (cycle.EndDate ?? DateTime.Today).Date;
            int activeDays = Math.Max(1, (effectiveEnd - cycle.StartDate.Date).Days + 1);
            var profitReport = await GetGeneralProfitReportAsync(cycle.Id, cycle.StartDate, effectiveEnd, cycle.Name);

            var purchasesCost = profitReport.TotalInvoicesCost;
            var wasteAmount = profitReport.WasteSellLoss;
            var wasteRatio = purchasesCost > 0m ? Math.Round((wasteAmount / purchasesCost) * 100m, 2) : 0m;
            var dailySales = Math.Round(profitReport.TotalDailySalesDeducted / activeDays, 2);
            var dailyProfit = Math.Round(profitReport.NetAccountingProfit / activeDays, 2);

            var dto = new CycleComparisonDto
            {
                CycleId = cycle.Id,
                CycleName = cycle.Name,
                StartDate = cycle.StartDate,
                EndDate = cycle.EndDate,
                ActiveDaysCount = activeDays,
                TotalSales = profitReport.TotalDailySalesDeducted,
                TotalPurchasesCost = purchasesCost,
                OperatingExpensesCost = profitReport.OperatingExpensesCost,
                NetProfit = profitReport.NetAccountingProfit,
                ProfitMarginPercent = profitReport.ProfitMarginPercent,
                DailyAverageSales = dailySales,
                DailyAverageProfit = dailyProfit,
                WasteAmount = wasteAmount,
                WasteRatioPercent = wasteRatio,
                IsReferenceCycle = baseline == null
            };

            if (baseline != null)
            {
                dto.SalesDeltaPercent = SafeDeltaPercent(dto.TotalSales, baseline.TotalSales);
                dto.DailySalesDeltaPercent = SafeDeltaPercent(dto.DailyAverageSales, baseline.DailyAverageSales);
                dto.NetProfitDeltaPercent = SafeDeltaPercent(dto.NetProfit, baseline.NetProfit);
                dto.WasteRatioDeltaPoints = Math.Round(dto.WasteRatioPercent - baseline.WasteRatioPercent, 2);
            }
            else
            {
                baseline = dto;
            }

            report.Cycles.Add(dto);

            foreach (var cat in profitReport.CategoryBreakdown)
            {
                decimal? catDelta = null;
                if (baseline.CycleId == cycle.Id)
                {
                    baselineCategoryProfit[cat.CategoryName] = cat.NetProfit;
                }
                else if (baselineCategoryProfit.TryGetValue(cat.CategoryName, out var baseProf))
                {
                    catDelta = SafeDeltaPercent(cat.NetProfit, baseProf);
                }

                report.CategoryRows.Add(new CategoryComparisonRowDto
                {
                    CategoryName = cat.CategoryName,
                    CycleId = cycle.Id,
                    CycleName = cycle.Name,
                    TotalCost = cat.TotalCost,
                    TotalSellValue = cat.TotalSellValue,
                    NetProfit = cat.NetProfit,
                    ProfitPercent = cat.ProfitPercent,
                    ProfitDeltaPercent = catDelta
                });
            }

            var cycleWasteRecords = await _db.Returns
                .Where(r => r.CycleId == cycle.Id && r.SourceType == ReturnSourceType.WasteOrDamage)
                .ToListAsync();
            foreach (var w in cycleWasteRecords)
            {
                wasteItems.Add(new HighWasteItemSummaryDto
                {
                    ItemName = string.IsNullOrWhiteSpace(w.Description) ? "هالك غير محدد" : w.Description,
                    CycleName = cycle.Name,
                    WasteCost = w.TotalCostReturned,
                    WasteSellValue = w.TotalSellReturned
                });
            }
        }

        report.TopWasteItems = wasteItems
            .OrderByDescending(w => w.WasteSellValue)
            .ThenByDescending(w => w.WasteCost)
            .Take(15)
            .ToList();

        return report;
    }

    private static decimal? SafeDeltaPercent(decimal current, decimal baseline)
    {
        if (baseline == 0m) return null;
        return Math.Round(((current - baseline) / Math.Abs(baseline)) * 100m, 2);
    }
}
