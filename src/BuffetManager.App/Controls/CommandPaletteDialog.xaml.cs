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
    private readonly IDbContextFactory<BuffetDbContext>? _dbFactory;
    private CancellationTokenSource? _ftsCts;

    public CommandPaletteEntry? SelectedCommand { get; private set; }

    public CommandPaletteDialog(IDbContextFactory<BuffetDbContext>? dbFactory = null)
    {
        _dbFactory = dbFactory;
        InitializeComponent();

        _allEntries.AddRange(new[]
        {
            new CommandPaletteEntry("فاتورة جديدة (معالج سهل)", "أمر سريع • تسجيل فاتورة جمعية أو خارجية", "F2", "nav", "invoices:NewInvoice"),
            new CommandPaletteEntry("التقفيل الليلي لليوم", "أمر سريع • إدخال مبيعات اليوم وإغلاق الدرج", "F3", "nav", "settlement:FocusInput"),
            new CommandPaletteEntry("تسجيل سداد أو مرتجع", "أمر سريع • كشف حساب الجمعية والمرتجعات", "F4", "nav", "returns"),
            new CommandPaletteEntry("تبديل المظهر (ليلي / نهاري)", "أمر سريع • تطبيق الثيم المريح فوراً", "", "theme"),
            new CommandPaletteEntry("اسأل حِسبة — المساعد المالي المحلي", "أمر سريع • استعلام قراءة فقط من الأرباح والسيولة", "Ctrl+I", "ask-hisba"),
            new CommandPaletteEntry("الإملاء الصوتي العربي (أوفلاين)", "أمر سريع • تسجيل فاتورة أو تقفيل كمسودة للمراجعة", "Ctrl+M", "voice-draft"),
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
            try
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
                            $"catalog:{it.Name}"));
                    }
                }
                catch (Exception ex)
                {
                    BuffetManager.Core.Services.AppLogger.LogWarning("CommandPaletteDialog.LoadEntries", ex.Message);
                }
            }

                SearchBox.Focus();
            }
            catch
            {
                // Palette stays functional
            }
        };

        Closed += (_, _) =>
        {
            try { _ftsCts?.Cancel(); } catch { }
            try { _ftsCts?.Dispose(); } catch { }
            _ftsCts = null;
        };
    }

    private async void SearchBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        var oldCts = _ftsCts;
        try { oldCts?.Cancel(); } catch { }
        try { oldCts?.Dispose(); } catch { }
        _ftsCts = null;

        try
        {
        var raw = SearchBox.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(raw))
        {
            ResultsList.ItemsSource = _allEntries;
            if (ResultsList.Items.Count > 0)
                ResultsList.SelectedIndex = 0;
            return;
        }

        var normQuery = GeminiInvoiceScannerService.NormalizeArabic(raw);
        var localMatches = _allEntries.Where(entry =>
            entry.Title.Contains(raw, StringComparison.OrdinalIgnoreCase) ||
            entry.Subtitle.Contains(raw, StringComparison.OrdinalIgnoreCase) ||
            (!string.IsNullOrEmpty(normQuery) &&
             GeminiInvoiceScannerService.NormalizeArabic(entry.Title).Contains(normQuery, StringComparison.Ordinal)))
            .ToList();

        ResultsList.ItemsSource = localMatches;
        if (ResultsList.Items.Count > 0)
            ResultsList.SelectedIndex = 0;

        if (_dbFactory != null && raw.Length >= 2)
        {
            var cts = _ftsCts = new CancellationTokenSource();
            try
            {
                await using var db = await _dbFactory.CreateDbContextAsync(cts.Token);
                var ftsHits = await CatalogSearchService.SearchAsync(db, raw, maxResults: 15, ct: cts.Token);
                if (cts.Token.IsCancellationRequested) return;

                var existingTitles = localMatches.Select(m => m.Title).ToHashSet(StringComparer.Ordinal);
                foreach (var hit in ftsHits)
                {
                    var title = $"صنف: {hit.Item.Name}";
                    if (!existingTitles.Add(title)) continue;
                    var bc = string.IsNullOrWhiteSpace(hit.Item.Barcode) ? string.Empty : $" • باركود: {hit.Item.Barcode}";
                    localMatches.Add(new CommandPaletteEntry(
                        title,
                        $"التكلفة {hit.Item.DefaultCostPrice:N2} ← البيع {hit.Item.DefaultSellPrice:N2} ج.م{bc}",
                        "F5",
                        "nav",
                        $"catalog:{hit.Item.Name}"));
                }

                ResultsList.ItemsSource = null;
                ResultsList.ItemsSource = localMatches;
                if (ResultsList.Items.Count > 0)
                    ResultsList.SelectedIndex = 0;
            }
            catch (OperationCanceledException) { }
            catch { }
        }
        }
        catch { }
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
