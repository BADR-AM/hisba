using BuffetManager.Core.Models;
using ClosedXML.Excel;
using QuestPDF.Drawing;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace BuffetManager.Core.Services;

public static class ReportExportService
{
    private const string PdfArabicFont = "Readex Pro";
    private static readonly string? BrandSvgMarkup;

    static ReportExportService()
    {
        QuestPDF.Settings.License = LicenseType.Community;
        QuestPDF.Settings.UseSystemFonts = true;

        var asm = typeof(ReportExportService).Assembly;
        foreach (var resName in asm.GetManifestResourceNames())
        {
            if (resName.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase))
            {
                using var stream = asm.GetManifestResourceStream(resName);
                if (stream != null)
                    FontManager.RegisterFontFromStream(stream);
            }
            else if (resName.EndsWith("icon.svg", StringComparison.OrdinalIgnoreCase))
            {
                using var svgStream = asm.GetManifestResourceStream(resName);
                if (svgStream != null)
                {
                    using var reader = new StreamReader(svgStream);
                    BrandSvgMarkup = reader.ReadToEnd();
                }
            }
        }

        try
        {
            var fontsDir = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            if (!string.IsNullOrWhiteSpace(fontsDir) && Directory.Exists(fontsDir))
            {
                foreach (var fontFile in new[] { "tahoma.ttf", "tahomabd.ttf", "segoeui.ttf", "segoeuib.ttf" })
                {
                    var path = Path.Combine(fontsDir, fontFile);
                    if (File.Exists(path))
                    {
                        using var stream = File.OpenRead(path);
                        FontManager.RegisterFontFromStream(stream);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.LogWarning("ReportExportService.StaticFonts", ex.Message);
        }
    }

    private static void RenderTitleRow(ColumnDescriptor col, string buffetTitle, float titleFontSize, string? dateText = null)
    {
        col.Item().Row(r =>
        {
            if (!string.IsNullOrWhiteSpace(BrandSvgMarkup))
                r.ConstantItem(26).Height(26).PaddingLeft(8).Svg(BrandSvgMarkup);
            r.RelativeItem().AlignMiddle().Text(buffetTitle).Bold().FontSize(titleFontSize).FontColor("#0F172A");
            if (!string.IsNullOrWhiteSpace(dateText))
                r.ConstantItem(200).AlignMiddle().AlignLeft().Text(dateText).FontSize(8).FontColor(Colors.Grey.Darken1);
        });
    }

    private static string Fmt(decimal val) => $"{val:N2}";

    public static void ExportMonthlyDailyRevenuePdf(MonthlyDailyRevenueReport report, string buffetTitle, string outputPath)
    {
        Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4.Landscape());
                page.Margin(22);
                page.ContentFromRightToLeft();
                page.DefaultTextStyle(x => x.FontFamily(PdfArabicFont).FontSize(9).FontColor(Colors.Grey.Darken4));

                page.Header().Column(col =>
                {
                    RenderTitleRow(col, buffetTitle, 14, $"تاريخ الطباعة: {DateTime.Now:yyyy-MM-dd HH:mm}");
                    col.Item().PaddingTop(4).Text($"تقرير الإيراد اليومي الشهري — {report.MonthLabel} ({report.CycleName})")
                        .Bold().FontSize(12).FontColor("#2563EB");
                    col.Item().PaddingVertical(6).LineHorizontal(1).LineColor("#CBD5E1");
                });

                page.Content().Column(col =>
                {
                    col.Item().Table(table =>
                    {
                        table.ColumnsDefinition(cols =>
                        {
                            cols.ConstantColumn(62); // التاريخ
                            cols.RelativeColumn();   // جمعية تكلفة
                            cols.RelativeColumn();   // جمعية متربح
                            cols.RelativeColumn();   // خارجي فوري
                            cols.RelativeColumn();   // مصروفات
                            cols.RelativeColumn();   // إضافة للأرضية
                            cols.RelativeColumn();   // مرتجعات
                            cols.RelativeColumn();   // كاش مسترد
                            cols.RelativeColumn();   // مبيعات مخصومة
                            cols.RelativeColumn();   // صافي الكاش
                            cols.RelativeColumn();   // سداد جمعية
                            cols.RelativeColumn();   // الأرضية نهاية اليوم
                            cols.RelativeColumn();   // دين الجمعية
                        });

                        static IContainer HeaderCell(IContainer c) =>
                            c.Background("#0F172A").Padding(4).AlignCenter().AlignMiddle();

                        static IContainer BodyCell(IContainer c, string bg) =>
                            c.Background(bg).BorderBottom(0.5f).BorderColor("#E2E8F0").Padding(3.5f).AlignCenter().AlignMiddle();

                        table.Header(h =>
                        {
                            string[] headers =
                            {
                                "التاريخ", "جمعية (تكلفة)", "جمعية (متربح)", "خارجي (فوري)",
                                "مصروفات", "مضاف للأرضية", "مرتجعات", "كاش مسترد", "مبيعات مخصومة", "صافي الكاش",
                                "سداد جمعية", "الأرضية", "دين الجمعية"
                            };
                            foreach (var hdr in headers)
                                h.Cell().Element(HeaderCell).Text(hdr).Bold().FontSize(7.5f).FontColor(Colors.White);
                        });

                        int idx = 0;
                        foreach (var row in report.Rows)
                        {
                            var bg = idx++ % 2 == 0 ? "#FFFFFF" : "#F8FAFC";
                            table.Cell().Element(c => BodyCell(c, bg)).Text(row.Date.ToString("yyyy-MM-dd")).FontSize(7.5f);
                            table.Cell().Element(c => BodyCell(c, bg)).Text(Fmt(row.GameyaInvoicesCost));
                            table.Cell().Element(c => BodyCell(c, bg)).Text(Fmt(row.GameyaInvoicesSell));
                            table.Cell().Element(c => BodyCell(c, bg)).Text(Fmt(row.ExternalGoodsCost)).FontColor("#DC2626");
                            table.Cell().Element(c => BodyCell(c, bg)).Text(Fmt(row.OperatingExpenses)).FontColor("#DC2626");
                            table.Cell().Element(c => BodyCell(c, bg)).Text(Fmt(row.TotalFloorAdded)).FontColor("#1D4ED8");
                            table.Cell().Element(c => BodyCell(c, bg)).Text(Fmt(row.ReturnsSellDeducted));
                            table.Cell().Element(c => BodyCell(c, bg)).Text(Fmt(row.CashRefunded)).FontColor("#059669");
                            table.Cell().Element(c => BodyCell(c, bg)).Text(Fmt(row.FloorSalesDeducted)).Bold();
                            table.Cell().Element(c => BodyCell(c, bg)).Text(Fmt(row.NetCashCollected)).Bold().FontColor("#059669");
                            table.Cell().Element(c => BodyCell(c, bg)).Text(Fmt(row.GameyaPaymentsMade));
                            table.Cell().Element(c => BodyCell(c, bg)).Text(Fmt(row.FloorEndOfDay)).FontColor("#1D4ED8");
                            table.Cell().Element(c => BodyCell(c, bg)).Text(Fmt(row.GameyaDebtEndOfDay)).FontColor("#D97706");
                        }

                        var totalCashRefunded = report.Rows.Sum(r => r.CashRefunded);
                        table.Cell().Element(c => BodyCell(c, "#E2E8F0")).Text("الإجمالي").Bold();
                        table.Cell().Element(c => BodyCell(c, "#E2E8F0")).Text(Fmt(report.TotalGameyaCost)).Bold();
                        table.Cell().Element(c => BodyCell(c, "#E2E8F0")).Text(Fmt(report.TotalGameyaSell)).Bold();
                        table.Cell().Element(c => BodyCell(c, "#E2E8F0")).Text(Fmt(report.TotalExternalGoodsCost)).Bold();
                        table.Cell().Element(c => BodyCell(c, "#E2E8F0")).Text(Fmt(report.TotalOperatingExpenses)).Bold();
                        table.Cell().Element(c => BodyCell(c, "#E2E8F0")).Text(Fmt(report.TotalFloorAdded)).Bold();
                        table.Cell().Element(c => BodyCell(c, "#E2E8F0")).Text(Fmt(report.TotalReturnsDeducted)).Bold();
                        table.Cell().Element(c => BodyCell(c, "#E2E8F0")).Text(Fmt(totalCashRefunded)).Bold();
                        table.Cell().Element(c => BodyCell(c, "#E2E8F0")).Text(Fmt(report.TotalFloorSalesDeducted)).Bold();
                        table.Cell().Element(c => BodyCell(c, "#D1FAE5")).Text(Fmt(report.TotalNetCashCollected)).Bold().FontColor("#065F46");
                        table.Cell().Element(c => BodyCell(c, "#E2E8F0")).Text(Fmt(report.TotalGameyaPayments)).Bold();
                        table.Cell().Element(c => BodyCell(c, "#E2E8F0")).Text(report.Rows.Any() ? Fmt(report.Rows[^1].FloorEndOfDay) : "-").Bold();
                        table.Cell().Element(c => BodyCell(c, "#E2E8F0")).Text(report.Rows.Any() ? Fmt(report.Rows[^1].GameyaDebtEndOfDay) : "-").Bold();
                    });

                    col.Item().PaddingTop(10).Background("#F1F5F9").Padding(8).Text(
                        "ملاحظة محاسبية: «صافي الكاش» يمثل إجمالي المبالغ المسحوبة من البوفيه يومياً (شاملة التكلفة والربح بعد خصم المشتريات والمصروفات الفورية)، وليس صافي الربح؛ يُرجى مراجعة «تقرير الربح العام» لمعرفة صافي الربح الحقيقي.")
                        .FontSize(8.5f).FontColor("#334155");
                });

                page.Footer().AlignCenter().Text(t =>
                {
                    t.Span("صفحة ");
                    t.CurrentPageNumber();
                    t.Span(" من ");
                    t.TotalPages();
                });
            });
        }).GeneratePdf(outputPath);
    }

    public static void ExportGeneralProfitPdf(
        GeneralProfitReport report,
        string buffetTitle,
        string outputPath,
        CycleComparisonReport? comparison = null)
    {
        Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(26);
                page.ContentFromRightToLeft();
                page.DefaultTextStyle(x => x.FontFamily(PdfArabicFont).FontSize(10).FontColor(Colors.Grey.Darken4));

                page.Header().Column(col =>
                {
                    RenderTitleRow(col, buffetTitle, 15, $"تاريخ الطباعة: {DateTime.Now:yyyy-MM-dd}");
                    col.Item().PaddingTop(4).Text($"تقرير الأرباح العام الحقيقي — {report.PeriodLabel} ({report.CycleName})")
                        .Bold().FontSize(12.5f).FontColor("#059669");
                    col.Item().PaddingVertical(6).LineHorizontal(1).LineColor("#CBD5E1");
                });

                page.Content().Column(col =>
                {
                    col.Spacing(10);

                    // Summary KPI Box
                    col.Item().Background("#ECFDF5").Border(1).BorderColor("#10B981").Padding(10).Row(r =>
                    {
                        r.RelativeItem().Column(c =>
                        {
                            c.Item().Text("صافي الربح المحاسبي الحقيقي").FontSize(10).FontColor("#065F46");
                            c.Item().Text($"{Fmt(report.NetAccountingProfit)} ج.م").Bold().FontSize(18).FontColor("#047857");
                        });
                        r.RelativeItem().Column(c =>
                        {
                            c.Item().Text("هامش ربح البضاعة (التربيح)").FontSize(10).FontColor("#0F172A");
                            c.Item().Text($"{Fmt(report.GrossInvoicesProfit)} ج.م ({report.ProfitMarginPercent}%)").Bold().FontSize(14).FontColor("#1D4ED8");
                        });
                        r.RelativeItem().Column(c =>
                        {
                            c.Item().Text("صافي الكاش المسحوب (إيراد)").FontSize(10).FontColor("#475569");
                            c.Item().Text($"{Fmt(report.TotalNetCashCollected)} ج.م").Bold().FontSize(14).FontColor("#334155");
                        });
                    });

                    // Detailed P&L Table
                    col.Item().Text("أولاً: تحليل التكاليف والتربيح وصافي الربح").Bold().FontSize(11).FontColor("#0F172A");
                    col.Item().Table(t =>
                    {
                        t.ColumnsDefinition(c =>
                        {
                            c.RelativeColumn(2);
                            c.RelativeColumn();
                            c.RelativeColumn();
                            c.RelativeColumn();
                        });

                        static IContainer Hdr(IContainer c) => c.Background("#0F172A").Padding(6);
                        static IContainer Cell(IContainer c, bool alt = false) =>
                            c.Background(alt ? "#F8FAFC" : "#FFFFFF").BorderBottom(0.5f).BorderColor("#E2E8F0").Padding(6);

                        t.Header(h =>
                        {
                            h.Cell().Element(Hdr).Text("البند").Bold().FontColor(Colors.White);
                            h.Cell().Element(Hdr).Text("التكلفة").Bold().FontColor(Colors.White);
                            h.Cell().Element(Hdr).Text("القيمة المتربحة").Bold().FontColor(Colors.White);
                            h.Cell().Element(Hdr).Text("الربح / الأثر").Bold().FontColor(Colors.White);
                        });

                        t.Cell().Element(c => Cell(c)).Text("فواتير الجمعية (آجل)");
                        t.Cell().Element(c => Cell(c)).Text(Fmt(report.GameyaCost));
                        t.Cell().Element(c => Cell(c)).Text(Fmt(report.GameyaSell));
                        t.Cell().Element(c => Cell(c)).Text(Fmt(report.GameyaMargin)).FontColor("#059669");

                        t.Cell().Element(c => Cell(c, true)).Text("فواتير خارجية (بضاعة تتربح)");
                        t.Cell().Element(c => Cell(c, true)).Text(Fmt(report.ExternalGoodsCost));
                        t.Cell().Element(c => Cell(c, true)).Text(Fmt(report.ExternalGoodsSell));
                        t.Cell().Element(c => Cell(c, true)).Text(Fmt(report.ExternalGoodsMargin)).FontColor("#059669");

                        t.Cell().Element(c => Cell(c)).Text("منها خامات تشغيل بدون تربيح (سكر/أكواب...)").FontColor("#64748B");
                        t.Cell().Element(c => Cell(c)).Text(Fmt(report.ConsumablesCostIncluded)).FontColor("#64748B");
                        t.Cell().Element(c => Cell(c)).Text("0.00").FontColor("#64748B");
                        t.Cell().Element(c => Cell(c)).Text("(مخصومة تلقائياً ضمن الإجمالي)").FontSize(8).FontColor("#64748B");

                        t.Cell().Element(c => Cell(c, true)).Text("مرتجعات الجمعية والخارجي والهالك");
                        t.Cell().Element(c => Cell(c, true)).Text(Fmt(report.GameyaReturnsCost + report.ExternalReturnsCost));
                        t.Cell().Element(c => Cell(c, true)).Text(Fmt(report.GameyaReturnsSell + report.ExternalReturnsSell + report.WasteSellLoss));
                        t.Cell().Element(c => Cell(c, true)).Text($"-{Fmt(report.TotalReturnsProfitImpact)}").FontColor("#DC2626");

                        t.Cell().Element(c => Cell(c)).Text("مصروفات تشغيلية خارجية بدون بضاعة");
                        t.Cell().Element(c => Cell(c)).Text(Fmt(report.OperatingExpensesCost));
                        t.Cell().Element(c => Cell(c)).Text("0.00");
                        t.Cell().Element(c => Cell(c)).Text($"-{Fmt(report.OperatingExpensesCost)}").FontColor("#DC2626");

                        t.Cell().Element(c => Cell(c, true)).Text("فروقات الجرد الفعلي (عجز/زيادة)");
                        t.Cell().Element(c => Cell(c, true)).Text("-");
                        t.Cell().Element(c => Cell(c, true)).Text("-");
                        t.Cell().Element(c => Cell(c, true)).Text(Fmt(report.InventoryAuditVariance));

                        t.Cell().Element(c => c.Background("#D1FAE5").Padding(6)).Text("صافي الربح المحاسبي النهائي").Bold();
                        t.Cell().Element(c => c.Background("#D1FAE5").Padding(6)).Text(Fmt(report.TotalInvoicesCost + report.OperatingExpensesCost)).Bold();
                        t.Cell().Element(c => c.Background("#D1FAE5").Padding(6)).Text(Fmt(report.TotalInvoicesSell)).Bold();
                        t.Cell().Element(c => c.Background("#D1FAE5").Padding(6)).Text($"{Fmt(report.NetAccountingProfit)} ج.م").Bold().FontColor("#065F46");
                    });

                    // Category Breakdown
                    if (report.CategoryBreakdown.Any())
                    {
                        col.Item().PaddingTop(4).Text("ثانياً: تحليل الأرباح حسب المجموعات (متضمناً ركن الشاي والإندومي)").Bold().FontSize(11).FontColor("#0F172A");
                        col.Item().Table(t =>
                        {
                            t.ColumnsDefinition(c =>
                            {
                                c.RelativeColumn(2);
                                c.RelativeColumn();
                                c.RelativeColumn();
                                c.RelativeColumn();
                                c.RelativeColumn();
                            });

                            static IContainer Hdr2(IContainer c) => c.Background("#334155").Padding(5);
                            static IContainer Cell2(IContainer c, bool alt = false) =>
                                c.Background(alt ? "#F8FAFC" : "#FFFFFF").BorderBottom(0.5f).BorderColor("#E2E8F0").Padding(5);

                            t.Header(h =>
                            {
                                h.Cell().Element(Hdr2).Text("المجموعة / الفئة").Bold().FontColor(Colors.White);
                                h.Cell().Element(Hdr2).Text("تكلفة البضاعة").Bold().FontColor(Colors.White);
                                h.Cell().Element(Hdr2).Text("تكلفة الخامات").Bold().FontColor(Colors.White);
                                h.Cell().Element(Hdr2).Text("إجمالي المتربح").Bold().FontColor(Colors.White);
                                h.Cell().Element(Hdr2).Text("صافي الربح").Bold().FontColor(Colors.White);
                            });

                            int idx = 0;
                            foreach (var cat in report.CategoryBreakdown)
                            {
                                bool alt = idx++ % 2 == 1;
                                t.Cell().Element(c => Cell2(c, alt)).Text(cat.CategoryName).Bold();
                                t.Cell().Element(c => Cell2(c, alt)).Text(Fmt(cat.GoodsCost));
                                t.Cell().Element(c => Cell2(c, alt)).Text(Fmt(cat.ConsumablesCost));
                                t.Cell().Element(c => Cell2(c, alt)).Text(Fmt(cat.TotalSellValue));
                                t.Cell().Element(c => Cell2(c, alt)).Text($"{Fmt(cat.NetProfit)} ({cat.ProfitPercent}%)").Bold().FontColor(cat.NetProfit >= 0 ? "#059669" : "#DC2626");
                            }
                        });
                    }

                    // Verification block
                    col.Item().Background("#F1F5F9").Padding(8).Column(vc =>
                    {
                        vc.Item().Text("ثالثاً: معادلة التحقق المالي الشاملة (أرصدة الأرضية والكاش والديون)").Bold().FontSize(10).FontColor("#0F172A");
                        vc.Item().Text($"أرضية أول المدة: {Fmt(report.PeriodStartFloor)} ج  |  أرضية آخر المدة: {Fmt(report.PeriodEndFloor)} ج  |  إجمالي مبيعات مخصومة: {Fmt(report.TotalDailySalesDeducted)} ج").FontSize(9);
                        vc.Item().Text($"صافي الكاش المحصل: {Fmt(report.TotalNetCashCollected)} ج  |  مدفوعات سداد الجمعية: {Fmt(report.TotalGameyaPaid)} ج  |  ربح معادلة التحقق: {Fmt(report.BalanceVerificationProfit)} ج").Bold().FontSize(9).FontColor("#0F766E");
                    });

                    // Cycle-over-cycle comparison section (#9)
                    if (comparison != null && comparison.Cycles.Count >= 2)
                    {
                        col.Item().PaddingTop(6).Text("رابعاً: مقارنة مع الدورة السابقة").Bold().FontSize(11).FontColor("#0F172A");
                        col.Item().Table(t =>
                        {
                            t.ColumnsDefinition(c =>
                            {
                                c.RelativeColumn(1.5f);
                                c.RelativeColumn();
                                c.RelativeColumn();
                                c.RelativeColumn();
                                c.RelativeColumn();
                                c.RelativeColumn();
                            });

                            static IContainer HdrC(IContainer c) => c.Background("#0F172A").Padding(5).AlignCenter();
                            static IContainer CellC(IContainer c, bool alt = false) =>
                                c.Background(alt ? "#F8FAFC" : "#FFFFFF").BorderBottom(0.5f).BorderColor("#E2E8F0").Padding(5).AlignCenter();

                            t.Header(h =>
                            {
                                foreach (var s in new[] { "الدورة", "الأيام", "المبيعات", "متوسط اليومي", "صافي الربح", "نسبة الهالك" })
                                    h.Cell().Element(HdrC).Text(s).Bold().FontColor(Colors.White).FontSize(8.5f);
                            });

                            int ci = 0;
                            foreach (var row in comparison.Cycles)
                            {
                                bool alt = ci++ % 2 == 1;
                                t.Cell().Element(c => CellC(c, alt)).Text(row.CycleName).Bold();
                                t.Cell().Element(c => CellC(c, alt)).Text(row.ActiveDaysCount.ToString());
                                t.Cell().Element(c => CellC(c, alt)).Text(FmtDelta(row.TotalSales, row.SalesDeltaPercent));
                                t.Cell().Element(c => CellC(c, alt)).Text(FmtDelta(row.DailyAverageSales, row.DailySalesDeltaPercent));
                                t.Cell().Element(c => CellC(c, alt)).Text(FmtDelta(row.NetProfit, row.NetProfitDeltaPercent)).Bold().FontColor(row.NetProfit >= 0 ? "#059669" : "#DC2626");
                                t.Cell().Element(c => CellC(c, alt)).Text($"{row.WasteRatioPercent:N2}%");
                            }
                        });
                    }
                });

                page.Footer().AlignCenter().Text(t =>
                {
                    t.Span("صفحة ");
                    t.CurrentPageNumber();
                    t.Span(" من ");
                    t.TotalPages();
                });
            });
        }).GeneratePdf(outputPath);
    }

    public static void ExportGameyaStatementPdf(GameyaStatementReport report, string buffetTitle, string outputPath)
    {
        Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(24);
                page.ContentFromRightToLeft();
                page.DefaultTextStyle(x => x.FontFamily(PdfArabicFont).FontSize(9.5f).FontColor(Colors.Grey.Darken4));

                page.Header().Column(col =>
                {
                    RenderTitleRow(col, buffetTitle, 14, $"تاريخ الطباعة: {DateTime.Now:yyyy-MM-dd}");
                    col.Item().Text($"كشف حساب دين الجمعية — {report.CycleName}").Bold().FontSize(12).FontColor("#D97706");
                    col.Item().PaddingTop(4).Text(
                        $"الرصيد الافتتاحي: {Fmt(report.OpeningDebt)} ج  |  المسحوب: {Fmt(report.TotalInvoicesDebit)} ج  |  المسدد: {Fmt(report.TotalPaymentsCredit)} ج  |  المرتجع: {Fmt(report.TotalReturnsCredit)} ج  |  الرصيد المتبقي: {Fmt(report.ClosingDebt)} ج")
                        .Bold().FontSize(9);
                    col.Item().PaddingVertical(6).LineHorizontal(1).LineColor("#CBD5E1");
                });

                page.Content().Table(table =>
                {
                    table.ColumnsDefinition(c =>
                    {
                        c.ConstantColumn(68);
                        c.RelativeColumn();
                        c.RelativeColumn();
                        c.RelativeColumn();
                        c.RelativeColumn();
                        c.RelativeColumn();
                        c.RelativeColumn();
                    });

                    static IContainer Hdr(IContainer c) => c.Background("#0F172A").Padding(5).AlignCenter();
                    static IContainer Cell(IContainer c, string bg) => c.Background(bg).BorderBottom(0.5f).BorderColor("#E2E8F0").Padding(4).AlignCenter();

                    table.Header(h =>
                    {
                        foreach (var s in new[] { "التاريخ", "نوع الحركة", "المرجع/البيان", "الرصيد قبل", "مدين (+)", "دائن (-)", "الرصيد بعد" })
                            h.Cell().Element(Hdr).Text(s).Bold().FontColor(Colors.White).FontSize(8.5f);
                    });

                    int idx = 0;
                    foreach (var row in report.Rows)
                    {
                        var bg = idx++ % 2 == 0 ? "#FFFFFF" : "#F8FAFC";
                        table.Cell().Element(c => Cell(c, bg)).Text(row.Date.ToString("yyyy-MM-dd"));
                        table.Cell().Element(c => Cell(c, bg)).Text(row.TransactionType);
                        table.Cell().Element(c => Cell(c, bg)).Text(row.Reference);
                        table.Cell().Element(c => Cell(c, bg)).Text(Fmt(row.BalanceBefore));
                        table.Cell().Element(c => Cell(c, bg)).Text(row.DebitAdded > 0 ? Fmt(row.DebitAdded) : "-").FontColor("#DC2626");
                        table.Cell().Element(c => Cell(c, bg)).Text(row.CreditDeducted > 0 ? Fmt(row.CreditDeducted) : "-").FontColor("#059669");
                        table.Cell().Element(c => Cell(c, bg)).Text(Fmt(row.BalanceAfter)).Bold();
                    }
                });

                page.Footer().AlignCenter().Text(t =>
                {
                    t.Span("صفحة ");
                    t.CurrentPageNumber();
                    t.Span(" من ");
                    t.TotalPages();
                });
            });
        }).GeneratePdf(outputPath);
    }

    public static void ExportInvoicePdf(Invoice invoice, decimal debtBefore, decimal debtAfter, string buffetTitle, string outputPath)
    {
        Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(24);
                page.ContentFromRightToLeft();
                page.DefaultTextStyle(x => x.FontFamily(PdfArabicFont).FontSize(9.5f));

                page.Header().Column(col =>
                {
                    RenderTitleRow(col, buffetTitle, 14, $"تاريخ الطباعة: {DateTime.Now:yyyy-MM-dd}");
                    var typeStr = invoice.SourceType switch
                    {
                        InvoiceSourceType.Gameya => "فاتورة جمعية (آجل)",
                        InvoiceSourceType.ExternalGoods => "فاتورة خارجية (بضاعة تتربح - فوري)",
                        _ => "مصروف تشغيلي خارجي"
                    };
                    col.Item().Text($"بيان تربيح فاتورة — {typeStr}").Bold().FontSize(12).FontColor("#2563EB");
                    col.Item().Text($"التاريخ: {invoice.InvoiceDate:yyyy-MM-dd}  |  رقم البيان: {invoice.StatementNumber ?? "-"}  |  رقم الإيصال: {invoice.ReceiptNumber ?? "-"}");
                    col.Item().PaddingVertical(6).LineHorizontal(1).LineColor("#CBD5E1");
                });

                page.Content().Column(col =>
                {
                    col.Item().Table(t =>
                    {
                        t.ColumnsDefinition(c =>
                        {
                            c.ConstantColumn(45);
                            c.RelativeColumn(2.4f);
                            c.RelativeColumn();
                            c.RelativeColumn();
                            c.RelativeColumn();
                            c.RelativeColumn();
                            c.RelativeColumn();
                        });

                        static IContainer Hdr(IContainer c) => c.Background("#0F172A").Padding(5).AlignCenter();
                        static IContainer Cell(IContainer c, string bg) => c.Background(bg).BorderBottom(0.5f).BorderColor("#E2E8F0").Padding(4).AlignCenter();

                        t.Header(h =>
                        {
                            foreach (var s in new[] { "الكمية", "الصنف", "تكلفة الوحدة", "إجمالي التكلفة", "بيع العبوة", "القيمة المتربحة", "الربح" })
                                h.Cell().Element(Hdr).Text(s).Bold().FontColor(Colors.White).FontSize(8.5f);
                        });

                        int idx = 0;
                        foreach (var l in invoice.Lines)
                        {
                            var bg = idx++ % 2 == 0 ? "#FFFFFF" : "#F8FAFC";
                            t.Cell().Element(c => Cell(c, bg)).Text($"{l.Quantity:G29}");
                            t.Cell().Element(c => Cell(c, bg)).AlignRight().Text(l.ItemName);
                            t.Cell().Element(c => Cell(c, bg)).Text(Fmt(l.UnitCostPrice));
                            t.Cell().Element(c => Cell(c, bg)).Text(Fmt(l.TotalCost));
                            t.Cell().Element(c => Cell(c, bg)).Text(l.PricingMode == PricingMode.ConsumableZero ? "خامة (0)" : Fmt(l.SellPricePerPack));
                            t.Cell().Element(c => Cell(c, bg)).Text(Fmt(l.TotalSellValue)).Bold().FontColor("#1D4ED8");
                            t.Cell().Element(c => Cell(c, bg)).Text(Fmt(l.LineProfit)).FontColor(l.LineProfit >= 0 ? "#059669" : "#DC2626");
                        }
                    });

                    col.Item().PaddingTop(10).Background("#F1F5F9").Padding(10).Row(r =>
                    {
                        r.RelativeItem().Text($"إجمالي التكلفة: {Fmt(invoice.TotalCost)} ج.م").Bold();
                        r.RelativeItem().Text($"إجمالي المتربح (يضاف للأرضية): {Fmt(invoice.TotalSellValue)} ج.م").Bold().FontColor("#1D4ED8");
                        r.RelativeItem().Text($"صافي ربح الفاتورة: {Fmt(invoice.ProfitMargin)} ج.م").Bold().FontColor("#059669");
                    });

                    if (invoice.SourceType == InvoiceSourceType.Gameya)
                    {
                        col.Item().PaddingTop(6).Background("#FFFBEB").Padding(8).Text(
                            $"حساب الجمعية: الرصيد قبل الفاتورة: {Fmt(debtBefore)} ج.م   |   صافي الفاتورة: {Fmt(invoice.TotalCost)} ج.م   |   الرصيد بعد الفاتورة: {Fmt(debtAfter)} ج.م")
                            .Bold().FontColor("#B45309");
                    }
                });
            });
        }).GeneratePdf(outputPath);
    }

    public static void ExportMonthlyDailyRevenueExcel(MonthlyDailyRevenueReport report, string outputPath)
    {
        using var wb = new XLWorkbook();
        wb.RightToLeft = true;
        var ws = wb.Worksheets.Add("الإيراد اليومي");

        ws.Cell(1, 1).Value = $"تقرير الإيراد اليومي الشهري — {report.MonthLabel} ({report.CycleName})";
        ws.Range(1, 1, 1, 13).Merge().Style.Font.SetBold().Font.SetFontSize(13);

        string[] headers =
        {
            "التاريخ", "جمعية (تكلفة)", "جمعية (متربح)", "خارجي بضاعة (تكلفة)",
            "مصروفات تشغيلية", "إضافة للأرضية", "مرتجعات مخصومة", "كاش مسترد", "المبيعات المخصومة",
            "صافي الكاش المستلم", "سداد الجمعية", "الأرضية آخر اليوم", "دين الجمعية آخر اليوم"
        };

        for (int i = 0; i < headers.Length; i++)
        {
            var cell = ws.Cell(3, i + 1);
            cell.Value = headers[i];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#0F172A");
            cell.Style.Font.FontColor = XLColor.White;
        }

        int r = 4;
        foreach (var row in report.Rows)
        {
            ws.Cell(r, 1).Value = row.Date.ToString("yyyy-MM-dd");
            ws.Cell(r, 2).Value = row.GameyaInvoicesCost;
            ws.Cell(r, 3).Value = row.GameyaInvoicesSell;
            ws.Cell(r, 4).Value = row.ExternalGoodsCost;
            ws.Cell(r, 5).Value = row.OperatingExpenses;
            ws.Cell(r, 6).Value = row.TotalFloorAdded;
            ws.Cell(r, 7).Value = row.ReturnsSellDeducted;
            ws.Cell(r, 8).Value = row.CashRefunded;
            ws.Cell(r, 9).Value = row.FloorSalesDeducted;
            ws.Cell(r, 10).Value = row.NetCashCollected;
            ws.Cell(r, 11).Value = row.GameyaPaymentsMade;
            ws.Cell(r, 12).Value = row.FloorEndOfDay;
            ws.Cell(r, 13).Value = row.GameyaDebtEndOfDay;
            ws.Range(r, 2, r, 13).Style.NumberFormat.Format = "#,##0.00";
            r++;
        }

        ws.Cell(r, 1).Value = "الإجمالي";
        ws.Cell(r, 2).Value = report.TotalGameyaCost;
        ws.Cell(r, 3).Value = report.TotalGameyaSell;
        ws.Cell(r, 4).Value = report.TotalExternalGoodsCost;
        ws.Cell(r, 5).Value = report.TotalOperatingExpenses;
        ws.Cell(r, 6).Value = report.TotalFloorAdded;
        ws.Cell(r, 7).Value = report.TotalReturnsDeducted;
        ws.Cell(r, 8).Value = report.Rows.Sum(x => x.CashRefunded);
        ws.Cell(r, 9).Value = report.TotalFloorSalesDeducted;
        ws.Cell(r, 10).Value = report.TotalNetCashCollected;
        ws.Cell(r, 11).Value = report.TotalGameyaPayments;
        ws.Cell(r, 12).Value = report.Rows.Any() ? report.Rows[^1].FloorEndOfDay : 0m;
        ws.Cell(r, 13).Value = report.Rows.Any() ? report.Rows[^1].GameyaDebtEndOfDay : 0m;
        ws.Range(r, 1, r, 13).Style.Font.Bold = true;
        ws.Range(r, 2, r, 13).Style.NumberFormat.Format = "#,##0.00";

        ws.Columns().AdjustToContents();
        wb.SaveAs(outputPath);
    }

    private static string FmtDelta(decimal val, decimal? deltaPercent) =>
        deltaPercent.HasValue
            ? $"{Fmt(val)} ({deltaPercent.Value:+#,##0.0;-#,##0.0;0.0}%)"
            : Fmt(val);

    public static void ExportGeneralProfitExcel(
        GeneralProfitReport report,
        string outputPath,
        CycleComparisonReport? comparison = null)
    {
        using var wb = new XLWorkbook();
        wb.RightToLeft = true;
        var ws = wb.Worksheets.Add("الأرباح العامة");

        ws.Cell(1, 1).Value = $"تقرير الأرباح العام الحقيقي — {report.PeriodLabel} ({report.CycleName})";
        ws.Range(1, 1, 1, 4).Merge().Style.Font.SetBold().Font.SetFontSize(13);

        var rows = new (string Label, decimal Cost, decimal Sell, decimal Impact)[]
        {
            ("فواتير الجمعية (آجل)", report.GameyaCost, report.GameyaSell, report.GameyaMargin),
            ("فواتير خارجية (بضاعة تتربح)", report.ExternalGoodsCost, report.ExternalGoodsSell, report.ExternalGoodsMargin),
            ("خامات تشغيل بدون تربيح (داخل الفواتير)", report.ConsumablesCostIncluded, 0, 0),
            ("أثر المرتجعات والهالك (مع كاش مسترد " + Fmt(report.ExternalReturnsCashRefunded) + ")", report.GameyaReturnsCost + report.ExternalReturnsCashRefunded, report.GameyaReturnsSell + report.ExternalReturnsSell + report.WasteSellLoss, -report.TotalReturnsProfitImpact),
            ("مصروفات تشغيلية بدون بضاعة", report.OperatingExpensesCost, 0, -report.OperatingExpensesCost),
            ("فروقات الجرد الفعلي", 0, 0, report.InventoryAuditVariance),
            ("صافي الربح المحاسبي النهائي", report.TotalInvoicesCost + report.OperatingExpensesCost, report.TotalInvoicesSell, report.NetAccountingProfit)
        };

        string[] headers = { "البند", "التكلفة", "القيمة المتربحة", "الربح / الأثر" };
        for (int i = 0; i < headers.Length; i++)
        {
            var c = ws.Cell(3, i + 1);
            c.Value = headers[i];
            c.Style.Font.Bold = true;
            c.Style.Fill.BackgroundColor = XLColor.FromHtml("#0F172A");
            c.Style.Font.FontColor = XLColor.White;
        }

        int r = 4;
        foreach (var item in rows)
        {
            ws.Cell(r, 1).Value = item.Label;
            ws.Cell(r, 2).Value = item.Cost;
            ws.Cell(r, 3).Value = item.Sell;
            ws.Cell(r, 4).Value = item.Impact;
            ws.Range(r, 2, r, 4).Style.NumberFormat.Format = "#,##0.00";
            r++;
        }
        ws.Row(r - 1).Style.Font.Bold = true;

        r += 1;
        ws.Cell(r, 1).Value = "التحقق المالي الشامل (أرصدة الأرضية والكاش والديون)";
        ws.Range(r, 1, r, 4).Merge().Style.Font.SetBold();
        r++;
        ws.Cell(r, 1).Value = "أرضية أول المدة";
        ws.Cell(r, 2).Value = report.PeriodStartFloor;
        ws.Cell(r, 3).Value = "أرضية آخر المدة";
        ws.Cell(r, 4).Value = report.PeriodEndFloor;
        ws.Range(r, 1, r, 4).Style.NumberFormat.Format = "#,##0.00";
        r++;
        ws.Cell(r, 1).Value = "صافي الكاش المحصل";
        ws.Cell(r, 2).Value = report.TotalNetCashCollected;
        ws.Cell(r, 3).Value = "ربح معادلة التحقق";
        ws.Cell(r, 4).Value = report.BalanceVerificationProfit;
        ws.Range(r, 1, r, 4).Style.NumberFormat.Format = "#,##0.00";
        ws.Row(r).Style.Font.Bold = true;

        ws.Columns().AdjustToContents();

        if (report.CategoryBreakdown.Any())
        {
            var wsCat = wb.Worksheets.Add("تحليل المجموعات");
            wsCat.Cell(1, 1).Value = $"تحليل الأرباح حسب المجموعات — {report.PeriodLabel}";
            wsCat.Range(1, 1, 1, 6).Merge().Style.Font.SetBold().Font.SetFontSize(13);
            string[] catHeaders = { "المجموعة / الفئة", "تكلفة البضاعة", "تكلفة الخامات", "إجمالي المتربح", "صافي الربح", "الربح %" };
            for (int i = 0; i < catHeaders.Length; i++)
            {
                var c = wsCat.Cell(3, i + 1);
                c.Value = catHeaders[i];
                c.Style.Font.Bold = true;
                c.Style.Fill.BackgroundColor = XLColor.FromHtml("#334155");
                c.Style.Font.FontColor = XLColor.White;
            }
            int cr = 4;
            foreach (var cat in report.CategoryBreakdown)
            {
                wsCat.Cell(cr, 1).Value = cat.CategoryName;
                wsCat.Cell(cr, 2).Value = cat.GoodsCost;
                wsCat.Cell(cr, 3).Value = cat.ConsumablesCost;
                wsCat.Cell(cr, 4).Value = cat.TotalSellValue;
                wsCat.Cell(cr, 5).Value = cat.NetProfit;
                wsCat.Cell(cr, 6).Value = $"{cat.ProfitPercent}%";
                wsCat.Range(cr, 2, cr, 5).Style.NumberFormat.Format = "#,##0.00";
                cr++;
            }
            wsCat.Columns().AdjustToContents();
        }

        if (comparison != null && comparison.Cycles.Count >= 2)
        {
            AddComparisonSheet(wb, comparison, "مقارنة مع الدورة السابقة");
        }

        wb.SaveAs(outputPath);
    }

    public static void ExportCycleComparisonPdf(CycleComparisonReport report, string buffetTitle, string outputPath)
    {
        Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4.Landscape());
                page.Margin(22);
                page.ContentFromRightToLeft();
                page.DefaultTextStyle(x => x.FontFamily(PdfArabicFont).FontSize(9).FontColor(Colors.Grey.Darken4));

                page.Header().Column(col =>
                {
                    RenderTitleRow(col, buffetTitle, 14, $"تاريخ الطباعة: {DateTime.Now:yyyy-MM-dd}");
                    col.Item().PaddingTop(4).Text($"تقرير مقارنة الدورات — المرجع: {report.ReferenceCycleName}").Bold().FontSize(12).FontColor("#2563EB");
                    col.Item().PaddingVertical(6).LineHorizontal(1).LineColor("#CBD5E1");
                });

                page.Content().Column(col =>
                {
                    col.Spacing(10);

                    col.Item().Text("أولاً: مقارنة الأداء المالي والمتوسطات اليومية بين الدورات").Bold().FontSize(11).FontColor("#0F172A");
                    col.Item().Table(t =>
                    {
                        t.ColumnsDefinition(c =>
                        {
                            c.RelativeColumn(1.5f);
                            c.ConstantColumn(52);
                            c.RelativeColumn();
                            c.RelativeColumn();
                            c.RelativeColumn();
                            c.RelativeColumn();
                            c.RelativeColumn();
                            c.RelativeColumn();
                        });

                        static IContainer Hdr(IContainer c) => c.Background("#0F172A").Padding(5).AlignCenter();
                        static IContainer Cell(IContainer c, string bg) => c.Background(bg).BorderBottom(0.5f).BorderColor("#E2E8F0").Padding(4).AlignCenter();

                        t.Header(h =>
                        {
                            foreach (var s in new[] { "الدورة", "الأيام", "المبيعات", "متوسط المبيعات/يوم", "صافي الربح", "تغير الربح %", "هامش الربح %", "نسبة الهالك %" })
                                h.Cell().Element(Hdr).Text(s).Bold().FontColor(Colors.White).FontSize(8.5f);
                        });

                        int idx = 0;
                        foreach (var c in report.Cycles)
                        {
                            var bg = idx++ % 2 == 0 ? "#FFFFFF" : "#F8FAFC";
                            t.Cell().Element(x => Cell(x, bg)).Text(c.CycleName).Bold();
                            t.Cell().Element(x => Cell(x, bg)).Text(c.ActiveDaysCount.ToString());
                            t.Cell().Element(x => Cell(x, bg)).Text(Fmt(c.TotalSales));
                            t.Cell().Element(x => Cell(x, bg)).Text(Fmt(c.DailyAverageSales));
                            t.Cell().Element(x => Cell(x, bg)).Text(Fmt(c.NetProfit)).Bold().FontColor(c.NetProfit >= 0 ? "#059669" : "#DC2626");
                            t.Cell().Element(x => Cell(x, bg)).Text(c.NetProfitDeltaPercent.HasValue ? $"{c.NetProfitDeltaPercent.Value:+#,##0.0;-#,##0.0;0.0}%" : "مرجع");
                            t.Cell().Element(x => Cell(x, bg)).Text($"{c.ProfitMarginPercent:N2}%");
                            t.Cell().Element(x => Cell(x, bg)).Text($"{c.WasteRatioPercent:N2}%");
                        }
                    });

                    if (report.CategoryRows.Any())
                    {
                        col.Item().Text("ثانياً: مقارنة التصنيفات والمجموعات").Bold().FontSize(11).FontColor("#0F172A");
                        col.Item().Table(t =>
                        {
                            t.ColumnsDefinition(c =>
                            {
                                c.RelativeColumn(1.4f);
                                c.RelativeColumn(1.2f);
                                c.RelativeColumn();
                                c.RelativeColumn();
                                c.RelativeColumn();
                                c.RelativeColumn();
                            });

                            static IContainer Hdr2(IContainer c) => c.Background("#334155").Padding(5).AlignCenter();
                            static IContainer Cell2(IContainer c, string bg) => c.Background(bg).BorderBottom(0.5f).BorderColor("#E2E8F0").Padding(4).AlignCenter();

                            t.Header(h =>
                            {
                                foreach (var s in new[] { "المجموعة / الفئة", "الدورة", "التكلفة", "المتربح", "صافي الربح", "التغير عن المرجع %" })
                                    h.Cell().Element(Hdr2).Text(s).Bold().FontColor(Colors.White).FontSize(8.5f);
                            });

                            int idx2 = 0;
                            foreach (var row in report.CategoryRows)
                            {
                                var bg = idx2++ % 2 == 0 ? "#FFFFFF" : "#F8FAFC";
                                t.Cell().Element(x => Cell2(x, bg)).Text(row.CategoryName).Bold();
                                t.Cell().Element(x => Cell2(x, bg)).Text(row.CycleName);
                                t.Cell().Element(x => Cell2(x, bg)).Text(Fmt(row.TotalCost));
                                t.Cell().Element(x => Cell2(x, bg)).Text(Fmt(row.TotalSellValue));
                                t.Cell().Element(x => Cell2(x, bg)).Text(Fmt(row.NetProfit)).FontColor(row.NetProfit >= 0 ? "#059669" : "#DC2626");
                                t.Cell().Element(x => Cell2(x, bg)).Text(row.ProfitDeltaPercent.HasValue ? $"{row.ProfitDeltaPercent.Value:+#,##0.0;-#,##0.0;0.0}%" : "-");
                            }
                        });
                    }

                    if (report.TopWasteItems.Any())
                    {
                        col.Item().PaddingTop(6).Text("ثالثاً: أكثر البنود والأصناف هالكاً").Bold().FontSize(11).FontColor("#B91C1C");
                        col.Item().Table(t =>
                        {
                            t.ColumnsDefinition(c =>
                            {
                                c.RelativeColumn(1.6f);
                                c.RelativeColumn(1.1f);
                                c.RelativeColumn();
                                c.RelativeColumn();
                            });

                            static IContainer HdrW(IContainer c) => c.Background("#7F1D1D").Padding(5).AlignCenter();
                            static IContainer CellW(IContainer c, string bg) => c.Background(bg).BorderBottom(0.5f).BorderColor("#E2E8F0").Padding(4).AlignCenter();

                            t.Header(h =>
                            {
                                foreach (var hdr in new[] { "البند / السبب", "الدورة", "تكلفة الهالك", "القيمة المتربحة" })
                                    h.Cell().Element(HdrW).Text(hdr).Bold().FontSize(8.5f).FontColor(Colors.White);
                            });

                            int idx3 = 0;
                            foreach (var w in report.TopWasteItems)
                            {
                                var bg = idx3++ % 2 == 0 ? "#FFFFFF" : "#FEF2F2";
                                t.Cell().Element(x => CellW(x, bg)).Text(w.ItemName).Bold();
                                t.Cell().Element(x => CellW(x, bg)).Text(w.CycleName);
                                t.Cell().Element(x => CellW(x, bg)).Text(Fmt(w.WasteCost));
                                t.Cell().Element(x => CellW(x, bg)).Text(Fmt(w.WasteSellValue)).FontColor("#DC2626").Bold();
                            }
                        });
                    }
                });

                page.Footer().AlignCenter().Text(t =>
                {
                    t.Span("صفحة ");
                    t.CurrentPageNumber();
                    t.Span(" من ");
                    t.TotalPages();
                });
            });
        }).GeneratePdf(outputPath);
    }

    public static void ExportCycleComparisonExcel(CycleComparisonReport report, string outputPath)
    {
        using var wb = new XLWorkbook();
        wb.RightToLeft = true;
        AddComparisonSheet(wb, report, "مقارنة الدورات");

        var wsCat = wb.Worksheets.Add("مقارنة التصنيفات");
        wsCat.Cell(1, 1).Value = "مقارنة التصنيفات والمجموعات";
        wsCat.Range(1, 1, 1, 6).Merge().Style.Font.SetBold().Font.SetFontSize(13);
        string[] catHeaders = { "المجموعة", "الدورة", "التكلفة", "المتربح", "صافي الربح", "التغير %" };
        for (int i = 0; i < catHeaders.Length; i++)
        {
            var c = wsCat.Cell(3, i + 1);
            c.Value = catHeaders[i];
            c.Style.Font.Bold = true;
            c.Style.Fill.BackgroundColor = XLColor.FromHtml("#334155");
            c.Style.Font.FontColor = XLColor.White;
        }
        int cr = 4;
        foreach (var row in report.CategoryRows)
        {
            wsCat.Cell(cr, 1).Value = row.CategoryName;
            wsCat.Cell(cr, 2).Value = row.CycleName;
            wsCat.Cell(cr, 3).Value = row.TotalCost;
            wsCat.Cell(cr, 4).Value = row.TotalSellValue;
            wsCat.Cell(cr, 5).Value = row.NetProfit;
            wsCat.Cell(cr, 6).Value = row.ProfitDeltaPercent.HasValue ? $"{row.ProfitDeltaPercent.Value:+#,##0.0;-#,##0.0;0.0}%" : "-";
            wsCat.Range(cr, 3, cr, 5).Style.NumberFormat.Format = "#,##0.00";
            cr++;
        }
        wsCat.Columns().AdjustToContents();

        if (report.TopWasteItems.Any())
        {
            var wsW = wb.Worksheets.Add("أكثر الهالك");
            wsW.Cell(1, 1).Value = "أكثر البنود والأصناف هالكاً";
            wsW.Range(1, 1, 1, 4).Merge().Style.Font.SetBold().Font.SetFontSize(13);
            string[] wHeaders = { "البند / السبب", "الدورة", "تكلفة الهالك", "القيمة المتربحة" };
            for (int i = 0; i < wHeaders.Length; i++)
            {
                var c = wsW.Cell(3, i + 1);
                c.Value = wHeaders[i];
                c.Style.Font.Bold = true;
                c.Style.Fill.BackgroundColor = XLColor.FromHtml("#7F1D1D");
                c.Style.Font.FontColor = XLColor.White;
            }
            int wr = 4;
            foreach (var w in report.TopWasteItems)
            {
                wsW.Cell(wr, 1).Value = w.ItemName;
                wsW.Cell(wr, 2).Value = w.CycleName;
                wsW.Cell(wr, 3).Value = w.WasteCost;
                wsW.Cell(wr, 4).Value = w.WasteSellValue;
                wsW.Range(wr, 3, wr, 4).Style.NumberFormat.Format = "#,##0.00";
                wr++;
            }
            wsW.Columns().AdjustToContents();
        }

        wb.SaveAs(outputPath);
    }

    private static void AddComparisonSheet(XLWorkbook wb, CycleComparisonReport report, string sheetName)
    {
        var ws = wb.Worksheets.Add(sheetName);
        ws.Cell(1, 1).Value = $"مقارنة الأداء بين الدورات — المرجع: {report.ReferenceCycleName}";
        ws.Range(1, 1, 1, 9).Merge().Style.Font.SetBold().Font.SetFontSize(13);

        string[] headers =
        {
            "الدورة", "الأيام", "إجمالي المبيعات", "متوسط المبيعات اليومي",
            "صافي الربح", "تغير الربح %", "هامش الربح %", "قيمة الهالك", "نسبة الهالك %"
        };
        for (int i = 0; i < headers.Length; i++)
        {
            var c = ws.Cell(3, i + 1);
            c.Value = headers[i];
            c.Style.Font.Bold = true;
            c.Style.Fill.BackgroundColor = XLColor.FromHtml("#0F172A");
            c.Style.Font.FontColor = XLColor.White;
        }

        int r = 4;
        foreach (var row in report.Cycles)
        {
            ws.Cell(r, 1).Value = row.CycleName;
            ws.Cell(r, 2).Value = row.ActiveDaysCount;
            ws.Cell(r, 3).Value = row.TotalSales;
            ws.Cell(r, 4).Value = row.DailyAverageSales;
            ws.Cell(r, 5).Value = row.NetProfit;
            ws.Cell(r, 6).Value = row.NetProfitDeltaPercent.HasValue ? $"{row.NetProfitDeltaPercent.Value:+#,##0.0;-#,##0.0;0.0}%" : "مرجع";
            ws.Cell(r, 7).Value = row.ProfitMarginPercent;
            ws.Cell(r, 8).Value = row.WasteAmount;
            ws.Cell(r, 9).Value = row.WasteRatioPercent;
            ws.Range(r, 3, r, 5).Style.NumberFormat.Format = "#,##0.00";
            ws.Cell(r, 8).Style.NumberFormat.Format = "#,##0.00";
            r++;
        }

        ws.Columns().AdjustToContents();
    }

    public static void ExportGameyaOrderPdf(
        IReadOnlyList<ReorderSuggestionDto> items,
        string buffetTitle,
        int targetDays,
        string outputPath)
    {
        var orderable = items.Where(i => i.SuggestedOrderQuantity > 0).ToList();
        Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(24);
                page.ContentFromRightToLeft();
                page.DefaultTextStyle(x => x.FontFamily(PdfArabicFont).FontSize(9.5f).FontColor(Colors.Grey.Darken4));

                page.Header().Column(col =>
                {
                    RenderTitleRow(col, buffetTitle, 14, $"تاريخ الطباعة: {DateTime.Now:yyyy-MM-dd}");
                    col.Item().Text($"مقترح طلبية الجمعية الذكية (تغطية {targetDays} يوماً)").Bold().FontSize(12).FontColor("#059669");
                    col.Item().PaddingVertical(6).LineHorizontal(1).LineColor("#CBD5E1");
                });

                page.Content().Column(col =>
                {
                    col.Spacing(8);
                    col.Item().Table(t =>
                    {
                        t.ColumnsDefinition(c =>
                        {
                            c.RelativeColumn(2.2f);
                            c.RelativeColumn();
                            c.RelativeColumn();
                            c.RelativeColumn();
                            c.RelativeColumn();
                            c.RelativeColumn();
                        });

                        static IContainer Hdr(IContainer c) => c.Background("#0F172A").Padding(5).AlignCenter();
                        static IContainer Cell(IContainer c, string bg) => c.Background(bg).BorderBottom(0.5f).BorderColor("#E2E8F0").Padding(4).AlignCenter();

                        t.Header(h =>
                        {
                            foreach (var s in new[] { "الصنف", "متوسط السحب/يوم", "نسبة الهالك %", "الكمية المقترحة", "سعر التكلفة", "التكلفة التقديرية" })
                                h.Cell().Element(Hdr).Text(s).Bold().FontColor(Colors.White).FontSize(8.5f);
                        });

                        int idx = 0;
                        foreach (var item in orderable)
                        {
                            var bg = item.IsHighWasteWarning ? "#FEF3C7" : (idx % 2 == 0 ? "#FFFFFF" : "#F8FAFC");
                            idx++;
                            t.Cell().Element(x => Cell(x, bg)).Text(item.ItemName).Bold();
                            t.Cell().Element(x => Cell(x, bg)).Text($"{item.AverageDailyConsumption:N2}");
                            t.Cell().Element(x => Cell(x, bg)).Text($"{item.WastePercent:N1}%");
                            t.Cell().Element(x => Cell(x, bg)).Text(item.SuggestedOrderQuantity.ToString()).Bold();
                            t.Cell().Element(x => Cell(x, bg)).Text(Fmt(item.UnitCostPrice));
                            t.Cell().Element(x => Cell(x, bg)).Text(Fmt(item.EstimatedOrderCost)).Bold();
                        }
                    });

                    col.Item().Background("#ECFDF5").Padding(8).Text($"إجمالي التكلفة التقديرية للطلبية ({orderable.Count} صنف): {Fmt(orderable.Sum(i => i.EstimatedOrderCost))} ج.م")
                        .Bold().FontSize(11).FontColor("#065F46");
                });
            });
        }).GeneratePdf(outputPath);
    }

    public static void ExportGameyaOrderExcel(
        IReadOnlyList<ReorderSuggestionDto> items,
        int targetDays,
        string outputPath)
    {
        using var wb = new XLWorkbook();
        wb.RightToLeft = true;
        var ws = wb.Worksheets.Add("طلبية الجمعية المقترحة");
        ws.Cell(1, 1).Value = $"مقترح طلبية الجمعية الذكية — مدة التغطية: {targetDays} يوماً";
        ws.Range(1, 1, 1, 7).Merge().Style.Font.SetBold().Font.SetFontSize(13);

        string[] headers = { "الصنف", "المجموعة", "متوسط السحب اليومي", "نسبة الهالك %", "الكمية المقترحة", "تكلفة الوحدة", "التكلفة التقديرية" };
        for (int i = 0; i < headers.Length; i++)
        {
            var c = ws.Cell(3, i + 1);
            c.Value = headers[i];
            c.Style.Font.Bold = true;
            c.Style.Fill.BackgroundColor = XLColor.FromHtml("#0F172A");
            c.Style.Font.FontColor = XLColor.White;
        }

        int r = 4;
        foreach (var item in items.Where(i => i.SuggestedOrderQuantity > 0))
        {
            ws.Cell(r, 1).Value = item.ItemName;
            ws.Cell(r, 2).Value = item.CategoryName;
            ws.Cell(r, 3).Value = item.AverageDailyConsumption;
            ws.Cell(r, 4).Value = item.WastePercent;
            ws.Cell(r, 5).Value = item.SuggestedOrderQuantity;
            ws.Cell(r, 6).Value = item.UnitCostPrice;
            ws.Cell(r, 7).Value = item.EstimatedOrderCost;
            ws.Range(r, 6, r, 7).Style.NumberFormat.Format = "#,##0.00";
            r++;
        }

        ws.Columns().AdjustToContents();
        wb.SaveAs(outputPath);
    }

    public static void ExportGameyaStatementExcel(GameyaStatementReport report, string outputPath)
    {
        using var wb = new XLWorkbook();
        wb.RightToLeft = true;
        var ws = wb.Worksheets.Add("كشف حساب الجمعية");

        ws.Cell(1, 1).Value = $"كشف حساب دين الجمعية — {report.CycleName}";
        ws.Range(1, 1, 1, 8).Merge().Style.Font.SetBold().Font.SetFontSize(13);

        ws.Cell(2, 1).Value = "افتتاحي:";
        ws.Cell(2, 2).Value = report.OpeningDebt;
        ws.Cell(2, 3).Value = "مسحوبات:";
        ws.Cell(2, 4).Value = report.TotalInvoicesDebit;
        ws.Cell(2, 5).Value = "مرتجع:";
        ws.Cell(2, 6).Value = report.TotalReturnsCredit;
        ws.Cell(2, 7).Value = "سداد:";
        ws.Cell(2, 8).Value = report.TotalPaymentsCredit;
        ws.Range(2, 1, 2, 8).Style.Font.Bold = true;
        ws.Range(2, 2, 2, 2).Style.NumberFormat.Format = "#,##0.00";
        ws.Range(2, 4, 2, 4).Style.NumberFormat.Format = "#,##0.00";
        ws.Range(2, 6, 2, 6).Style.NumberFormat.Format = "#,##0.00";
        ws.Range(2, 8, 2, 8).Style.NumberFormat.Format = "#,##0.00";

        string[] headers = { "التاريخ", "الحركة", "البيان/المرجع", "الرصيد قبل", "مدين (+)", "دائن (-)", "الرصيد بعد", "ملاحظات" };
        for (int i = 0; i < headers.Length; i++)
        {
            var c = ws.Cell(4, i + 1);
            c.Value = headers[i];
            c.Style.Font.Bold = true;
            c.Style.Fill.BackgroundColor = XLColor.FromHtml("#0F172A");
            c.Style.Font.FontColor = XLColor.White;
        }

        int r = 5;
        foreach (var row in report.Rows)
        {
            ws.Cell(r, 1).Value = row.Date.ToString("yyyy-MM-dd");
            ws.Cell(r, 2).Value = row.TransactionType;
            ws.Cell(r, 3).Value = row.Reference;
            ws.Cell(r, 4).Value = row.BalanceBefore;
            ws.Cell(r, 5).Value = row.DebitAdded;
            ws.Cell(r, 6).Value = row.CreditDeducted;
            ws.Cell(r, 7).Value = row.BalanceAfter;
            ws.Cell(r, 8).Value = row.Notes ?? string.Empty;
            ws.Range(r, 4, r, 7).Style.NumberFormat.Format = "#,##0.00";
            r++;
        }

        ws.Cell(r, 1).Value = "الرصيد الختامي المتبقي";
        ws.Cell(r, 7).Value = report.ClosingDebt;
        ws.Range(r, 1, r, 8).Style.Font.Bold = true;
        ws.Cell(r, 7).Style.NumberFormat.Format = "#,##0.00";

        ws.Columns().AdjustToContents();
        wb.SaveAs(outputPath);
    }

    public static void ExportBarcodeLabelsPdf(
        IReadOnlyList<CatalogItem> items,
        string buffetTitle,
        string outputPath)
    {
        var active = items.Where(i => i.IsActive).ToList();
        if (active.Count == 0)
            active = items.ToList();

        Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(18);
                page.PageColor(Colors.White);
                page.ContentFromRightToLeft();
                page.DefaultTextStyle(t => t.FontFamily(PdfArabicFont).FontSize(10).FontColor("#0F172A"));

                page.Header().PaddingBottom(10).Row(row =>
                {
                    row.RelativeItem().Column(col =>
                    {
                        col.Item().Text($"ملصقات باركود الأصناف — {buffetTitle}").Bold().FontSize(14);
                        col.Item().Text($"تاريخ الطباعة: {DateTime.Now:yyyy-MM-dd HH:mm} | العدد: {active.Count} صنف")
                            .FontSize(9).FontColor("#64748B");
                    });
                    if (!string.IsNullOrEmpty(BrandSvgMarkup))
                    {
                        row.ConstantItem(32).Height(32).Svg(BrandSvgMarkup);
                    }
                });

                page.Content().Table(table =>
                {
                    table.ColumnsDefinition(cols =>
                    {
                        cols.RelativeColumn();
                        cols.RelativeColumn();
                        cols.RelativeColumn();
                    });

                    foreach (var item in active)
                    {
                        var code = BarcodeService.NormalizeBarcode(item.Barcode)
                            ?? BarcodeService.GenerateInternalCode(item.Id);
                        var pngBytes = BarcodeService.RenderBarcodePngBytes(code, 300, 78, 4);
                        var sellText = item.PricingMode == PricingMode.ConsumableZero
                            ? "استهلاك داخلي"
                            : $"{item.DefaultUnitSellPrice:N2} ج.م";

                        table.Cell().Padding(4).Border(1).BorderColor("#CBD5E1").Padding(6).Column(cell =>
                        {
                            cell.Spacing(3);
                            cell.Item().Text(item.Name).Bold().FontSize(10).ClampLines(1);
                            cell.Item().Text(sellText).FontSize(9).FontColor("#059669").Bold();
                            cell.Item().Height(42).Image(pngBytes).FitArea();
                            cell.Item().AlignCenter().Text(code).FontSize(8).FontColor("#475569");
                        });
                    }

                    // Fill trailing cells of last row so QuestPDF border grid stays clean
                    int remainder = active.Count % 3;
                    if (remainder > 0)
                    {
                        for (int k = 0; k < 3 - remainder; k++)
                        {
                            table.Cell().Padding(4);
                        }
                    }
                });
            });
        }).GeneratePdf(outputPath);
    }
}
