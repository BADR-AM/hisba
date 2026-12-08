using BuffetManager.Core.Models;
using ClosedXML.Excel;
using QuestPDF.Drawing;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace BuffetManager.Core.Services;

public static class ReportExportService
{
    static ReportExportService()
    {
        QuestPDF.Settings.License = LicenseType.Community;
        QuestPDF.Settings.UseSystemFonts = true;

        var fontsDir = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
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
                page.DefaultTextStyle(x => x.FontFamily("Tahoma").FontSize(9).FontColor(Colors.Grey.Darken4));

                page.Header().Column(col =>
                {
                    col.Item().Row(r =>
                    {
                        r.RelativeItem().Text(buffetTitle).Bold().FontSize(14).FontColor("#1E3A5F");
                        r.ConstantItem(200).AlignLeft().Text($"تاريخ الطباعة: {DateTime.Now:yyyy-MM-dd HH:mm}").FontSize(8).FontColor(Colors.Grey.Darken1);
                    });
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
                            cols.ConstantColumn(65); // التاريخ
                            cols.RelativeColumn();   // جمعية تكلفة
                            cols.RelativeColumn();   // جمعية متربح
                            cols.RelativeColumn();   // خارجي فوري
                            cols.RelativeColumn();   // مصروفات
                            cols.RelativeColumn();   // مرتجعات
                            cols.RelativeColumn();   // مبيعات مخصومة
                            cols.RelativeColumn();   // صافي الكاش
                            cols.RelativeColumn();   // سداد جمعية
                            cols.RelativeColumn();   // الأرضية نهاية اليوم
                            cols.RelativeColumn();   // دين الجمعية
                        });

                        static IContainer HeaderCell(IContainer c) =>
                            c.Background("#1E3A5F").Padding(5).AlignCenter().AlignMiddle();

                        static IContainer BodyCell(IContainer c, string bg) =>
                            c.Background(bg).BorderBottom(0.5f).BorderColor("#E2E8F0").Padding(4).AlignCenter().AlignMiddle();

                        table.Header(h =>
                        {
                            string[] headers =
                            {
                                "التاريخ", "جمعية (تكلفة)", "جمعية (متربح)", "خارجي (فوري)",
                                "مصروفات", "مرتجعات", "مبيعات مخصومة", "صافي الكاش",
                                "سداد جمعية", "الأرضية", "دين الجمعية"
                            };
                            foreach (var hdr in headers)
                                h.Cell().Element(HeaderCell).Text(hdr).Bold().FontSize(8).FontColor(Colors.White);
                        });

                        int idx = 0;
                        foreach (var row in report.Rows)
                        {
                            var bg = idx++ % 2 == 0 ? "#FFFFFF" : "#F8FAFC";
                            table.Cell().Element(c => BodyCell(c, bg)).Text(row.Date.ToString("yyyy-MM-dd")).FontSize(8);
                            table.Cell().Element(c => BodyCell(c, bg)).Text(Fmt(row.GameyaInvoicesCost));
                            table.Cell().Element(c => BodyCell(c, bg)).Text(Fmt(row.GameyaInvoicesSell));
                            table.Cell().Element(c => BodyCell(c, bg)).Text(Fmt(row.ExternalGoodsCost)).FontColor("#DC2626");
                            table.Cell().Element(c => BodyCell(c, bg)).Text(Fmt(row.OperatingExpenses)).FontColor("#DC2626");
                            table.Cell().Element(c => BodyCell(c, bg)).Text(Fmt(row.ReturnsSellDeducted));
                            table.Cell().Element(c => BodyCell(c, bg)).Text(Fmt(row.FloorSalesDeducted)).Bold();
                            table.Cell().Element(c => BodyCell(c, bg)).Text(Fmt(row.NetCashCollected)).Bold().FontColor("#059669");
                            table.Cell().Element(c => BodyCell(c, bg)).Text(Fmt(row.GameyaPaymentsMade));
                            table.Cell().Element(c => BodyCell(c, bg)).Text(Fmt(row.FloorEndOfDay)).FontColor("#1D4ED8");
                            table.Cell().Element(c => BodyCell(c, bg)).Text(Fmt(row.GameyaDebtEndOfDay)).FontColor("#D97706");
                        }

                        // Totals Row
                        table.Cell().Element(c => BodyCell(c, "#E2E8F0")).Text("الإجمالي").Bold();
                        table.Cell().Element(c => BodyCell(c, "#E2E8F0")).Text(Fmt(report.TotalGameyaCost)).Bold();
                        table.Cell().Element(c => BodyCell(c, "#E2E8F0")).Text(Fmt(report.TotalGameyaSell)).Bold();
                        table.Cell().Element(c => BodyCell(c, "#E2E8F0")).Text(Fmt(report.TotalExternalGoodsCost)).Bold();
                        table.Cell().Element(c => BodyCell(c, "#E2E8F0")).Text(Fmt(report.TotalOperatingExpenses)).Bold();
                        table.Cell().Element(c => BodyCell(c, "#E2E8F0")).Text(Fmt(report.TotalReturnsDeducted)).Bold();
                        table.Cell().Element(c => BodyCell(c, "#E2E8F0")).Text(Fmt(report.TotalFloorSalesDeducted)).Bold();
                        table.Cell().Element(c => BodyCell(c, "#D1FAE5")).Text(Fmt(report.TotalNetCashCollected)).Bold().FontColor("#065F46");
                        table.Cell().Element(c => BodyCell(c, "#E2E8F0")).Text(Fmt(report.TotalGameyaPayments)).Bold();
                        table.Cell().Element(c => BodyCell(c, "#E2E8F0")).Text("-");
                        table.Cell().Element(c => BodyCell(c, "#E2E8F0")).Text("-");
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

    public static void ExportGeneralProfitPdf(GeneralProfitReport report, string buffetTitle, string outputPath)
    {
        Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(26);
                page.ContentFromRightToLeft();
                page.DefaultTextStyle(x => x.FontFamily("Tahoma").FontSize(10).FontColor(Colors.Grey.Darken4));

                page.Header().Column(col =>
                {
                    col.Item().Row(r =>
                    {
                        r.RelativeItem().Text(buffetTitle).Bold().FontSize(15).FontColor("#1E3A5F");
                        r.ConstantItem(180).AlignLeft().Text($"تاريخ الطباعة: {DateTime.Now:yyyy-MM-dd}").FontSize(8.5f).FontColor(Colors.Grey.Darken1);
                    });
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
                            c.Item().Text("هامش ربح البضاعة (التربيح)").FontSize(10).FontColor("#1E3A5F");
                            c.Item().Text($"{Fmt(report.GrossInvoicesProfit)} ج.م ({report.ProfitMarginPercent}%)").Bold().FontSize(14).FontColor("#1D4ED8");
                        });
                        r.RelativeItem().Column(c =>
                        {
                            c.Item().Text("صافي الكاش المسحوب (إيراد)").FontSize(10).FontColor("#475569");
                            c.Item().Text($"{Fmt(report.TotalNetCashCollected)} ج.م").Bold().FontSize(14).FontColor("#334155");
                        });
                    });

                    // Detailed P&L Table
                    col.Item().Text("أولاً: تحليل التكاليف والتربيح وصافي الربح").Bold().FontSize(11).FontColor("#1E3A5F");
                    col.Item().Table(t =>
                    {
                        t.ColumnsDefinition(c =>
                        {
                            c.RelativeColumn(2);
                            c.RelativeColumn();
                            c.RelativeColumn();
                            c.RelativeColumn();
                        });

                        static IContainer Hdr(IContainer c) => c.Background("#1E3A5F").Padding(6);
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
                        col.Item().PaddingTop(4).Text("ثانياً: تحليل الأرباح حسب المجموعات (متضمناً ركن الشاي والإندومي)").Bold().FontSize(11).FontColor("#1E3A5F");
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
                        vc.Item().Text("ثالثاً: معادلة التحقق المالي الشاملة (أرصدة الأرضية والكاش والديون)").Bold().FontSize(10).FontColor("#1E3A5F");
                        vc.Item().Text($"أرضية أول المدة: {Fmt(report.PeriodStartFloor)} ج  |  أرضية آخر المدة: {Fmt(report.PeriodEndFloor)} ج  |  إجمالي مبيعات مخصومة: {Fmt(report.TotalDailySalesDeducted)} ج").FontSize(9);
                        vc.Item().Text($"صافي الكاش المحصل: {Fmt(report.TotalNetCashCollected)} ج  |  مدفوعات سداد الجمعية: {Fmt(report.TotalGameyaPaid)} ج  |  ربح معادلة التحقق: {Fmt(report.BalanceVerificationProfit)} ج").Bold().FontSize(9).FontColor("#0F766E");
                    });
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
                page.DefaultTextStyle(x => x.FontFamily("Tahoma").FontSize(9.5f).FontColor(Colors.Grey.Darken4));

                page.Header().Column(col =>
                {
                    col.Item().Text(buffetTitle).Bold().FontSize(14).FontColor("#1E3A5F");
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

                    static IContainer Hdr(IContainer c) => c.Background("#1E3A5F").Padding(5).AlignCenter();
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
                page.DefaultTextStyle(x => x.FontFamily("Tahoma").FontSize(9.5f));

                page.Header().Column(col =>
                {
                    col.Item().Text(buffetTitle).Bold().FontSize(14).FontColor("#1E3A5F");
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

                        static IContainer Hdr(IContainer c) => c.Background("#1E3A5F").Padding(5).AlignCenter();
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
        ws.Range(1, 1, 1, 11).Merge().Style.Font.SetBold().Font.SetFontSize(13);

        string[] headers =
        {
            "التاريخ", "جمعية (تكلفة)", "جمعية (متربح)", "خارجي بضاعة (تكلفة)",
            "مصروفات تشغيلية", "إضافة للأرضية", "مرتجعات مخصومة", "المبيعات المخصومة",
            "صافي الكاش المستلم", "سداد الجمعية", "الأرضية آخر اليوم", "دين الجمعية آخر اليوم"
        };

        for (int i = 0; i < headers.Length; i++)
        {
            var cell = ws.Cell(3, i + 1);
            cell.Value = headers[i];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#1E3A5F");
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
            ws.Cell(r, 8).Value = row.FloorSalesDeducted;
            ws.Cell(r, 9).Value = row.NetCashCollected;
            ws.Cell(r, 10).Value = row.GameyaPaymentsMade;
            ws.Cell(r, 11).Value = row.FloorEndOfDay;
            ws.Cell(r, 12).Value = row.GameyaDebtEndOfDay;
            ws.Range(r, 2, r, 12).Style.NumberFormat.Format = "#,##0.00";
            r++;
        }

        ws.Cell(r, 1).Value = "الإجمالي";
        ws.Cell(r, 2).Value = report.TotalGameyaCost;
        ws.Cell(r, 3).Value = report.TotalGameyaSell;
        ws.Cell(r, 4).Value = report.TotalExternalGoodsCost;
        ws.Cell(r, 5).Value = report.TotalOperatingExpenses;
        ws.Cell(r, 6).Value = report.TotalFloorAdded;
        ws.Cell(r, 7).Value = report.TotalReturnsDeducted;
        ws.Cell(r, 8).Value = report.TotalFloorSalesDeducted;
        ws.Cell(r, 9).Value = report.TotalNetCashCollected;
        ws.Cell(r, 10).Value = report.TotalGameyaPayments;
        ws.Range(r, 1, r, 12).Style.Font.Bold = true;
        ws.Range(r, 2, r, 12).Style.NumberFormat.Format = "#,##0.00";

        ws.Columns().AdjustToContents();
        wb.SaveAs(outputPath);
    }

    public static void ExportGeneralProfitExcel(GeneralProfitReport report, string outputPath)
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
            ("أثر المرتجعات والهالك", report.GameyaReturnsCost + report.ExternalReturnsCost, report.GameyaReturnsSell + report.ExternalReturnsSell + report.WasteSellLoss, -report.TotalReturnsProfitImpact),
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
            c.Style.Fill.BackgroundColor = XLColor.FromHtml("#1E3A5F");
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

        ws.Columns().AdjustToContents();
        wb.SaveAs(outputPath);
    }

    public static void ExportGameyaStatementExcel(GameyaStatementReport report, string outputPath)
    {
        using var wb = new XLWorkbook();
        wb.RightToLeft = true;
        var ws = wb.Worksheets.Add("كشف حساب الجمعية");

        ws.Cell(1, 1).Value = $"كشف حساب دين الجمعية — {report.CycleName}";
        ws.Range(1, 1, 1, 7).Merge().Style.Font.SetBold().Font.SetFontSize(13);

        string[] headers = { "التاريخ", "الحركة", "البيان/المرجع", "الرصيد قبل", "مدين (+)", "دائن (-)", "الرصيد بعد" };
        for (int i = 0; i < headers.Length; i++)
        {
            var c = ws.Cell(3, i + 1);
            c.Value = headers[i];
            c.Style.Font.Bold = true;
            c.Style.Fill.BackgroundColor = XLColor.FromHtml("#1E3A5F");
            c.Style.Font.FontColor = XLColor.White;
        }

        int r = 4;
        foreach (var row in report.Rows)
        {
            ws.Cell(r, 1).Value = row.Date.ToString("yyyy-MM-dd");
            ws.Cell(r, 2).Value = row.TransactionType;
            ws.Cell(r, 3).Value = row.Reference;
            ws.Cell(r, 4).Value = row.BalanceBefore;
            ws.Cell(r, 5).Value = row.DebitAdded;
            ws.Cell(r, 6).Value = row.CreditDeducted;
            ws.Cell(r, 7).Value = row.BalanceAfter;
            ws.Range(r, 4, r, 7).Style.NumberFormat.Format = "#,##0.00";
            r++;
        }

        ws.Columns().AdjustToContents();
        wb.SaveAs(outputPath);
    }
}
