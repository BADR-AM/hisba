using BuffetManager.Core.Data;
using BuffetManager.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace BuffetManager.Core.Services;

/// <summary>
/// خدمة التقارير التحليلية وكشوف الحساب ومقارنة الدورات.
/// </summary>
public class FinancialReportingService
{
    private readonly BuffetDbContext _db;
    private readonly CoreLedgerService _ledger;

    public FinancialReportingService(BuffetDbContext db, CoreLedgerService? ledger = null)
    {
        _db = db;
        _ledger = ledger ?? new CoreLedgerService(db);
    }

    public async Task<CycleDashboardSummary> GetDashboardSummaryAsync(int cycleId, DateTime referenceDate)
    {
        var cycle = await _db.TrainingCycles.FindAsync(cycleId)
            ?? throw new InvalidOperationException("الدورة غير موجودة.");

        var day = referenceDate.Date;
        var monthStart = new DateTime(day.Year, day.Month, 1);
        var monthEnd = monthStart.AddMonths(1).AddDays(-1);

        var currentFloor = await _ledger.ComputeFloorBalanceAsync(cycleId);
        var currentDebt = await _ledger.ComputeGameyaDebtAtCycleEndAsync(cycleId);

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
        var cycleProfitReport = await GetGeneralProfitReportAsync(cycleId, DateTime.MinValue, DateTime.MaxValue, cycle.Name);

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
            .Where(s => s.CycleId == cycleId && s.Date.Date <= end)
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
        foreach (var d in audits.Where(a => a.AuditDate.Date >= start).Select(a => a.AuditDate.Date)) activeDates.Add(d);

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
            .Include(r => r.Lines)
            .ThenInclude(l => l.CatalogItem)
            .ThenInclude(ci => ci!.Category)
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

        var startFloor = from <= DateTime.MinValue.AddDays(1)
            ? cycle.OpeningFloor
            : await _ledger.ComputeFloorBalanceAsync(cycleId, from.AddDays(-1));
        var endFloor = await _ledger.ComputeFloorBalanceAsync(cycleId, to == DateTime.MaxValue.Date ? null : to);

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

        var categoryAcc = new Dictionary<string, CategoryProfitRow>(StringComparer.Ordinal);
        foreach (var l in allGoodsLines)
        {
            var catName = l.Category?.Name ?? "أصناف غير مصنفة";
            var isGroup = l.Category?.IsProfitGroup ?? false;
            if (!categoryAcc.TryGetValue(catName, out var row))
            {
                row = new CategoryProfitRow { CategoryName = catName, IsProfitGroup = isGroup };
                categoryAcc[catName] = row;
            }
            if (l.PricingMode == PricingMode.ConsumableZero)
                row.ConsumablesCost += l.TotalCost;
            else
                row.GoodsCost += l.TotalCost;
            row.TotalSellValue += l.TotalSellValue;
        }

        // Subtract itemized and lump-sum returns / waste consistently with NetAccountingProfit
        foreach (var ret in returns)
        {
            if (ret.Lines.Count == 0)
            {
                const string unallocatedCat = "مرتجعات/هالك عام";
                if (!categoryAcc.TryGetValue(unallocatedCat, out var row))
                {
                    row = new CategoryProfitRow { CategoryName = unallocatedCat, IsProfitGroup = false };
                    categoryAcc[unallocatedCat] = row;
                }
                if (ret.SourceType == ReturnSourceType.Gameya)
                    row.GoodsCost -= ret.TotalCostReturned;
                else if (ret.SourceType == ReturnSourceType.External)
                    row.GoodsCost -= ret.CashRefunded;
                row.TotalSellValue -= ret.TotalSellReturned;
                continue;
            }

            decimal totalLineSell = ret.Lines.Sum(x => x.TotalSellValue);
            foreach (var rl in ret.Lines)
            {
                var catName = rl.CatalogItem?.Category?.Name ?? "أصناف غير مصنفة";
                var isGroup = rl.CatalogItem?.Category?.IsProfitGroup ?? false;
                if (!categoryAcc.TryGetValue(catName, out var row))
                {
                    row = new CategoryProfitRow { CategoryName = catName, IsProfitGroup = isGroup };
                    categoryAcc[catName] = row;
                }

                if (ret.SourceType == ReturnSourceType.Gameya)
                {
                    if (rl.CatalogItem?.PricingMode == PricingMode.ConsumableZero)
                        row.ConsumablesCost -= rl.TotalCost;
                    else
                        row.GoodsCost -= rl.TotalCost;
                }
                else if (ret.SourceType == ReturnSourceType.External)
                {
                    decimal allocatedRefund = totalLineSell > 0m
                        ? Math.Round(ret.CashRefunded * (rl.TotalSellValue / totalLineSell), 2)
                        : (ret.Lines.Count > 0 ? Math.Round(ret.CashRefunded / ret.Lines.Count, 2) : 0m);
                    if (rl.CatalogItem?.PricingMode == PricingMode.ConsumableZero)
                        row.ConsumablesCost -= allocatedRefund;
                    else
                        row.GoodsCost -= allocatedRefund;
                }
                row.TotalSellValue -= rl.TotalSellValue;
            }
        }

        var categoryGroups = categoryAcc.Values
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

        var events = new List<(DateTime Date, int Order, int EntityId, string Type, string Ref, decimal Debit, decimal Credit, string? Notes)>();

        foreach (var inv in invoices)
        {
            var refStr = string.IsNullOrWhiteSpace(inv.StatementNumber)
                ? $"فاتورة #{inv.Id}"
                : $"بيان {inv.StatementNumber}" + (string.IsNullOrWhiteSpace(inv.ReceiptNumber) ? "" : $" / إيصال {inv.ReceiptNumber}");
            events.Add((inv.InvoiceDate.Date, 1, inv.Id, "فاتورة جمعية", refStr, inv.TotalCost, 0m, inv.Notes));
        }

        foreach (var ret in returns)
        {
            events.Add((ret.ReturnDate.Date, 2, ret.Id, "مرتجع للجمعية", ret.Description, 0m, ret.TotalCostReturned, ret.Notes));
        }

        foreach (var pay in payments)
        {
            events.Add((pay.PaymentDate.Date, 3, pay.Id, "دفعة سداد آجل", pay.ReceiptRef ?? $"سداد #{pay.Id}", 0m, pay.Amount, pay.Notes));
        }

        var ordered = events.OrderBy(e => e.Date).ThenBy(e => e.Order).ThenBy(e => e.EntityId).ToList();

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
            var profitReport = await GetGeneralProfitReportAsync(cycle.Id, DateTime.MinValue, DateTime.MaxValue, cycle.Name);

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
