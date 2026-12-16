using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using BuffetManager.App.ViewModels;
using Wpf.Ui.Controls;

namespace BuffetManager.App.Views.Wizards;

public partial class CycleCloseWizardDialog : FluentWindow
{
    private readonly CyclesAndSettingsViewModel _vm;
    private int _step = 1;

    public CycleCloseWizardDialog(CyclesAndSettingsViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();
        Loaded += (_, _) => GoToStep(1);
    }

    private void GoToStep(int step)
    {
        _step = Math.Clamp(step, 1, 3);
        ErrorText.Text = string.Empty;

        Step1Panel.Visibility = _step == 1 ? Visibility.Visible : Visibility.Collapsed;
        Step2Panel.Visibility = _step == 2 ? Visibility.Visible : Visibility.Collapsed;
        Step3Panel.Visibility = _step == 3 ? Visibility.Visible : Visibility.Collapsed;

        PrevBtn.Visibility = _step > 1 ? Visibility.Visible : Visibility.Collapsed;
        NextBtn.Visibility = _step < 3 ? Visibility.Visible : Visibility.Collapsed;
        ConfirmBtn.Visibility = _step == 3 ? Visibility.Visible : Visibility.Collapsed;
        NextBtn.Content = _step == 1 ? "التالي: الجرد الفعلي" : "التالي: الدورة الجديدة";

        UpdateStepCircle(Step2Circle, Step2CircleText, _step >= 2);
        UpdateStepCircle(Step3Circle, Step3CircleText, _step >= 3);

        if (_step == 2)
            Dispatcher.BeginInvoke(() => { ActualFloorBox.Focus(); ActualFloorBox.SelectAll(); });
        else if (_step == 3)
            Dispatcher.BeginInvoke(() => NewCycleNameBox.Focus());
    }

    private static void UpdateStepCircle(System.Windows.Controls.Border circle, System.Windows.Controls.TextBlock label, bool active)
    {
        circle.Background = active ? new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81)) : Brushes.Transparent;
        label.Foreground = active ? Brushes.White : (Brush)Application.Current.Resources["PrimaryTextBrush"];
    }

    private void Step1Header_Click(object sender, MouseButtonEventArgs e) => GoToStep(1);
    private void Step2Header_Click(object sender, MouseButtonEventArgs e) => GoToStep(2);
    private void Step3Header_Click(object sender, MouseButtonEventArgs e) => GoToStep(3);
    private void Prev_Click(object sender, RoutedEventArgs e) => GoToStep(_step - 1);
    private void Next_Click(object sender, RoutedEventArgs e) => GoToStep(_step + 1);

    private async void Confirm_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (await _vm.CloseCycleAndStartNewCoreAsync())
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
            ErrorText.Text = $"تعذر تقفيل الدورة: {ex.Message}";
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
