using System.Windows.Input;
using BuffetManager.Core.Data;
using BuffetManager.Core.Services;
using Microsoft.EntityFrameworkCore;
using Wpf.Ui.Controls;

namespace BuffetManager.App.Controls;

public sealed record CommandPaletteEntry(
    string Title,
    string Subtitle,
    string Shortcut,
    string ActionKey,
    string? Payload = null);

public partial class CommandPaletteDialog : FluentWindow
{
    private readonly List<CommandPaletteEntry> _allEntries = new();

    public CommandPaletteEntry? SelectedCommand { get; private set; }

    public CommandPaletteDialog(IDbContextFactory<BuffetDbContext>? dbFactory = null)
    {
        InitializeComponent();

        _allEntries.AddRange(new[]
        {
            new CommandPaletteEntry("فاتورة جديدة (معالج سهل)", "أمر سريع • تسجيل فاتورة جمعية أو خارجية", "F2", "nav", "invoices:NewInvoice"),
            new CommandPaletteEntry("التقفيل الليلي لليوم", "أمر سريع • إدخال مبيعات اليوم وإغلاق الدرج", "F3", "nav", "settlement:FocusInput"),
            new CommandPaletteEntry("تسجيل سداد أو مرتجع", "أمر سريع • كشف حساب الجمعية والمرتجعات", "F4", "nav", "returns"),
            new CommandPaletteEntry("تبديل المظهر (ليلي / نهاري)", "أمر سريع • تطبيق الثيم المريح فوراً", "", "theme"),
            new CommandPaletteEntry("تشغيل / إيقاف خادم الموبايل", "أمر سريع • المزامنة الميدانية (/hisba-sync)", "", "server"),
            new CommandPaletteEntry("نسخ احتياطي سريع لقاعدة البيانات", "أمر سريع • حفظ نسخة فورية آمنة", "", "backup"),
            new CommandPaletteEntry("لوحة التحكم والملخص المالي", "شاشة رئيسية", "F1", "nav", "dashboard"),
            new CommandPaletteEntry("الفواتير والتربيح", "شاشة رئيسية", "F2", "nav", "invoices"),
            new CommandPaletteEntry("التقفيل اليومي", "شاشة رئيسية", "F3", "nav", "settlement"),
            new CommandPaletteEntry("المرتجعات والجمعية", "شاشة رئيسية", "F4", "nav", "returns"),
            new CommandPaletteEntry("الكتالوج وطلب الشراء", "شاشة رئيسية", "F5", "nav", "catalog"),
            new CommandPaletteEntry("التقارير والأرباح ومقارنة الدورات", "شاشة رئيسية", "F6", "nav", "reports"),
            new CommandPaletteEntry("الدورات والجرد الفعلي", "شاشة رئيسية", "F7", "nav", "cycles"),
            new CommandPaletteEntry("إعدادات النظام والأمان وسجل التدقيق", "شاشة رئيسية", "F12", "nav", "settings"),
        });

        Loaded += async (_, _) =>
        {
            ResultsList.ItemsSource = _allEntries;
            if (ResultsList.Items.Count > 0)
                ResultsList.SelectedIndex = 0;

            if (dbFactory != null)
            {
                try
                {
                    await using var db = await dbFactory.CreateDbContextAsync();
                    var items = await db.CatalogItems.AsNoTracking()
                        .Where(c => c.IsActive)
                        .OrderBy(c => c.Name)
                        .Take(150)
                        .Select(c => new { c.Name, c.Barcode, c.DefaultCostPrice, c.DefaultSellPrice })
                        .ToListAsync();

                    foreach (var it in items)
                    {
                        var bc = string.IsNullOrWhiteSpace(it.Barcode) ? string.Empty : $" • باركود: {it.Barcode}";
                        _allEntries.Add(new CommandPaletteEntry(
                            $"صنف: {it.Name}",
                            $"التكلفة {it.DefaultCostPrice:N2} ← البيع {it.DefaultSellPrice:N2} ج.م{bc}",
                            "F5",
                            "nav",
                            "catalog"));
                    }
                }
                catch
                {
                    // Palette stays functional without catalog entries if DB is busy
                }
            }

            SearchBox.Focus();
        };
    }

    private void SearchBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        var raw = SearchBox.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(raw))
        {
            ResultsList.ItemsSource = _allEntries;
        }
        else
        {
            var normQuery = GeminiInvoiceScannerService.NormalizeArabic(raw);
            ResultsList.ItemsSource = _allEntries.Where(entry =>
                entry.Title.Contains(raw, StringComparison.OrdinalIgnoreCase) ||
                entry.Subtitle.Contains(raw, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrEmpty(normQuery) &&
                 GeminiInvoiceScannerService.NormalizeArabic(entry.Title).Contains(normQuery, StringComparison.Ordinal)))
                .ToList();
        }

        if (ResultsList.Items.Count > 0)
            ResultsList.SelectedIndex = 0;
    }

    private void ExecuteCurrentSelection()
    {
        if (ResultsList.SelectedItem is CommandPaletteEntry entry)
        {
            SelectedCommand = entry;
            DialogResult = true;
            Close();
        }
    }

    private void ResultsList_MouseDoubleClick(object sender, MouseButtonEventArgs e) => ExecuteCurrentSelection();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            DialogResult = false;
            Close();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            ExecuteCurrentSelection();
            e.Handled = true;
        }
        else if (e.Key == Key.Down && ResultsList.Items.Count > 0)
        {
            ResultsList.SelectedIndex = Math.Min(ResultsList.Items.Count - 1, ResultsList.SelectedIndex + 1);
            ResultsList.ScrollIntoView(ResultsList.SelectedItem);
            e.Handled = true;
        }
        else if (e.Key == Key.Up && ResultsList.Items.Count > 0)
        {
            ResultsList.SelectedIndex = Math.Max(0, ResultsList.SelectedIndex - 1);
            ResultsList.ScrollIntoView(ResultsList.SelectedItem);
            e.Handled = true;
        }
    }
}
