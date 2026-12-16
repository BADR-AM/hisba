using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BuffetManager.App.ViewModels;
using BuffetManager.Core.Models;
using Wpf.Ui.Controls;

namespace BuffetManager.App.Views.Wizards;

public partial class CatalogItemWizardDialog : FluentWindow
{
    private readonly CatalogViewModel _vm;
    private int _step = 1;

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
            GoToStep(1);
            ItemNameBox.Focus();
        };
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
            ? new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81))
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
            ErrorText.Text = $"تعذر حفظ الصنف: {ex.Message}";
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Cancel_Click(sender, e);
            e.Handled = true;
        }
    }
}
