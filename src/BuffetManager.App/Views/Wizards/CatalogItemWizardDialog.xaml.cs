using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BuffetManager.App.ViewModels;
using BuffetManager.Core.Models;
using BuffetManager.Core.Services;
using Wpf.Ui.Controls;

namespace BuffetManager.App.Views.Wizards;

public partial class CatalogItemWizardDialog : FluentWindow
{
    private readonly CatalogViewModel _vm;
    private int _step = 1;
    private bool _isSaving;

    public CatalogItemWizardDialog(CatalogViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();

        WizardTitleBar.Title = vm.EditingItemId > 0
            ? $"تعديل صنف: {vm.ItemName}"
            : "معالج إضافة صنف جديد للكتالوج";

        Loaded += (_, _) =>
        {
            SyncPricingCards();
            UpdateBarcodePreview();
            _vm.PropertyChanged += OnVmPropertyChanged;
            GoToStep(1);
            ItemNameBox.Focus();
        };
        Unloaded += (_, _) => _vm.PropertyChanged -= OnVmPropertyChanged;
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CatalogViewModel.ItemBarcode))
            UpdateBarcodePreview();
    }

    private void UpdateBarcodePreview()
    {
        try
        {
            var normalized = BarcodeService.NormalizeBarcode(_vm.ItemBarcode);
            if (string.IsNullOrEmpty(normalized))
            {
                BarcodePreviewImg.Source = null;
                return;
            }
            var png = BarcodeService.RenderBarcodePngBytes(normalized, 260, 68, 4);
            using var ms = new MemoryStream(png);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            BarcodePreviewImg.Source = bmp;
        }
        catch
        {
            BarcodePreviewImg.Source = null;
        }
    }

    private void SyncPricingCards()
    {
        ModeUnitBtn.IsChecked = _vm.PricingMode == PricingMode.UnitBased;
        ModeDirectBtn.IsChecked = _vm.PricingMode == PricingMode.DirectPrice;
        ModeZeroBtn.IsChecked = _vm.PricingMode == PricingMode.ConsumableZero;
    }

    private void GoToStep(int step)
    {
        _step = Math.Clamp(step, 1, 2);
        ErrorText.Text = string.Empty;

        Step1Panel.Visibility = _step == 1 ? Visibility.Visible : Visibility.Collapsed;
        Step2Panel.Visibility = _step == 2 ? Visibility.Visible : Visibility.Collapsed;

        PrevBtn.Visibility = _step > 1 ? Visibility.Visible : Visibility.Collapsed;
        NextBtn.Visibility = _step < 2 ? Visibility.Visible : Visibility.Collapsed;
        SaveBtn.Visibility = _step == 2 ? Visibility.Visible : Visibility.Collapsed;

        Step2Circle.Background = _step >= 2
            ? (TryFindResource("AccentEmeraldButtonBrush") as Brush ?? new SolidColorBrush(Color.FromRgb(0x04, 0x78, 0x57)))
            : Brushes.Transparent;
        Step2CircleText.Foreground = _step >= 2
            ? Brushes.White
            : (Brush)Application.Current.Resources["PrimaryTextBrush"];
    }

    private void PricingCard_Click(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton rb && rb.Tag is string tag && Enum.TryParse<PricingMode>(tag, out var mode))
        {
            _vm.PricingMode = mode;
        }
    }

    private void Step1Header_Click(object sender, MouseButtonEventArgs e) => GoToStep(1);

    private void Step2Header_Click(object sender, MouseButtonEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_vm.ItemName))
        {
            ErrorText.Text = "يرجى إدخال اسم الصنف أولاً.";
            ItemNameBox.Focus();
            return;
        }
        GoToStep(2);
    }

    private void Prev_Click(object sender, RoutedEventArgs e) => GoToStep(1);

    private void Next_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_vm.ItemName))
        {
            ErrorText.Text = "يرجى إدخال اسم الصنف أولاً.";
            ItemNameBox.Focus();
            return;
        }
        GoToStep(2);
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_isSaving) return;
        _isSaving = true;
        SaveBtn.IsEnabled = false;
        if (Keyboard.FocusedElement is FrameworkElement focused)
            focused.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateSource();
        try
        {
            if (await _vm.SaveItemCoreAsync())
            {
                DialogResult = true;
                Close();
            }
            else
            {
                ErrorText.Text = _vm.StatusMessage;
            }
        }
        catch (Exception ex)
        {
            BuffetManager.Core.Services.AppLogger.LogError("CatalogItemWizard.Save", "Failed saving catalog item", ex);
            ErrorText.Text = $"تعذر حفظ الصنف: {ex.Message}";
        }
        finally
        {
            _isSaving = false;
            SaveBtn.IsEnabled = true;
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ItemBarcodeBox.IsKeyboardFocusWithin)
        {
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape)
        {
            Cancel_Click(sender, e);
            e.Handled = true;
        }
    }
}
