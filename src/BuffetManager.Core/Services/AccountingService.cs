using BuffetManager.Core.Data;
using BuffetManager.Core.Models;

namespace BuffetManager.Core.Services;

/// <summary>
/// واجهة موحّدة (Facade) تحفظ التوافقية مع وحدات العرض والاختبارات مع تفويض كل نطاق لخدمته المتخصصة.
/// </summary>
public class AccountingService
{
    public CoreLedgerService Ledger { get; }
    public FinancialReportingService Reporting { get; }
    public ExecutiveAlertService Alerts { get; }

    public AccountingService(BuffetDbContext db)
    {
        Ledger = new CoreLedgerService(db);
        Reporting = new FinancialReportingService(db, Ledger);
        Alerts = new ExecutiveAlertService(db, Ledger);
    }

    public static void ComputeLineTotals(InvoiceLine line, InvoiceSourceType sourceType) =>
        CoreLedgerService.ComputeLineTotals(line, sourceType);

    public static void ComputeInvoiceTotals(Invoice invoice) =>
        CoreLedgerService.ComputeInvoiceTotals(invoice);

    public Task<TrainingCycle> GetOrCreateActiveCycleAsync() =>
        Ledger.GetOrCreateActiveCycleAsync();

    public Task<decimal> ComputeGameyaDebtAtCycleEndAsync(int cycleId) =>
        Ledger.ComputeGameyaDebtAtCycleEndAsync(cycleId);

    public Task<decimal> ComputeFloorBalanceAsync(int cycleId, DateTime? upToDateInclusive = null) =>
        Ledger.ComputeFloorBalanceAsync(cycleId, upToDateInclusive);

    public Task<Invoice> SaveInvoiceAsync(Invoice invoice, bool updateCatalogDefaults = true) =>
        Ledger.SaveInvoiceAsync(invoice, updateCatalogDefaults);

    public Task DeleteInvoiceAsync(int invoiceId) =>
        Ledger.DeleteInvoiceAsync(invoiceId);

    public Task<DailySettlement> RecordDailySettlementAsync(int cycleId, DateTime date, decimal floorSalesDeducted, string? notes = null) =>
        Ledger.RecordDailySettlementAsync(cycleId, date, floorSalesDeducted, notes);

    public Task DeleteDailySettlementAsync(int settlementId) =>
        Ledger.DeleteDailySettlementAsync(settlementId);

    public Task RecalculateDailySettlementsAsync(int cycleId) =>
        Ledger.RecalculateDailySettlementsAsync(cycleId);

    public Task<GameyaPayment> RecordGameyaPaymentAsync(GameyaPayment payment) =>
        Ledger.RecordGameyaPaymentAsync(payment);

    public Task DeleteGameyaPaymentAsync(int paymentId) =>
        Ledger.DeleteGameyaPaymentAsync(paymentId);

    public Task<ReturnRecord> RecordReturnAsync(ReturnRecord record) =>
        Ledger.RecordReturnAsync(record);

    public Task DeleteReturnAsync(int returnId) =>
        Ledger.DeleteReturnAsync(returnId);

    public Task<(InventoryAudit Audit, TrainingCycle NewCycle)> CloseCycleWithAuditAsync(
        int cycleId,
        decimal actualClosingFloor,
        string newCycleName,
        string? notes = null,
        IReadOnlyList<InventoryAuditLine>? auditLines = null) =>
        Ledger.CloseCycleWithAuditAsync(cycleId, actualClosingFloor, newCycleName, notes, auditLines);

    public Task<CycleDashboardSummary> GetDashboardSummaryAsync(int cycleId, DateTime referenceDate) =>
        Reporting.GetDashboardSummaryAsync(cycleId, referenceDate);

    public Task<MonthlyDailyRevenueReport> GetMonthlyDailyRevenueReportAsync(int cycleId, int year, int month) =>
        Reporting.GetMonthlyDailyRevenueReportAsync(cycleId, year, month);

    public Task<GeneralProfitReport> GetGeneralProfitReportAsync(int cycleId, DateTime fromDate, DateTime toDate, string periodLabel) =>
        Reporting.GetGeneralProfitReportAsync(cycleId, fromDate, toDate, periodLabel);

    public Task<GameyaStatementReport> GetGameyaStatementAsync(int cycleId, DateTime? fromDate = null, DateTime? toDate = null) =>
        Reporting.GetGameyaStatementAsync(cycleId, fromDate, toDate);

    public Task<CycleComparisonReport> CompareCyclesAsync(IReadOnlyList<int> cycleIds) =>
        Reporting.CompareCyclesAsync(cycleIds);

    public Task<List<DashboardAlert>> GetActiveAlertsAsync(int activeCycleId) =>
        Alerts.GetActiveAlertsAsync(activeCycleId);

    public Task<CatalogImportResult> ImportCatalogItemsAsync(
        IEnumerable<CatalogImportLineInput> lines,
        int? defaultCategoryId = null,
        bool updateExistingPrices = false) =>
        Ledger.ImportCatalogItemsAsync(lines, defaultCategoryId, updateExistingPrices);

    public Task<Invoice?> FindPotentialDuplicateInvoiceAsync(
        int cycleId,
        DateTime invoiceDate,
        decimal totalCost,
        string? statementNumber,
        string? receiptNumber,
        int excludeInvoiceId = 0) =>
        Ledger.FindPotentialDuplicateInvoiceAsync(cycleId, invoiceDate, totalCost, statementNumber, receiptNumber, excludeInvoiceId);

    public Task LearnCatalogAliasAsync(int catalogItemId, string rawAliasName, string source = "ManualLink") =>
        Ledger.LearnCatalogAliasAsync(catalogItemId, rawAliasName, source);
}
