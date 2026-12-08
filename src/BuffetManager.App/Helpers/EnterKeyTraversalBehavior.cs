using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Wpf.Ui.Controls;

namespace BuffetManager.App.Helpers;

/// <summary>
/// Behavior بسيط يحوّل ضغطة Enter إلى انتقال للحقل التالي أو تنفيذ Command محدد لتسريع الإدخال بلوحة المفاتيح
/// </summary>
public static class EnterKeyTraversalBehavior
{
    public static readonly DependencyProperty IsEnabledProperty =
        DependencyProperty.RegisterAttached(
            "IsEnabled",
            typeof(bool),
            typeof(EnterKeyTraversalBehavior),
            new UIPropertyMetadata(false, OnIsEnabledChanged));

    public static bool GetIsEnabled(DependencyObject obj) => (bool)obj.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject obj, bool value) => obj.SetValue(IsEnabledProperty, value);

    public static readonly DependencyProperty NextTargetProperty =
        DependencyProperty.RegisterAttached(
            "NextTarget",
            typeof(UIElement),
            typeof(EnterKeyTraversalBehavior),
            new UIPropertyMetadata(null));

    public static UIElement? GetNextTarget(DependencyObject obj) => (UIElement?)obj.GetValue(NextTargetProperty);
    public static void SetNextTarget(DependencyObject obj, UIElement? value) => obj.SetValue(NextTargetProperty, value);

    public static readonly DependencyProperty ExecuteCommandOnEnterProperty =
        DependencyProperty.RegisterAttached(
            "ExecuteCommandOnEnter",
            typeof(ICommand),
            typeof(EnterKeyTraversalBehavior),
            new UIPropertyMetadata(null));

    public static ICommand? GetExecuteCommandOnEnter(DependencyObject obj) => (ICommand?)obj.GetValue(ExecuteCommandOnEnterProperty);
    public static void SetExecuteCommandOnEnter(DependencyObject obj, ICommand? value) => obj.SetValue(ExecuteCommandOnEnterProperty, value);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element) return;

        if ((bool)e.NewValue)
            element.PreviewKeyDown += Element_PreviewKeyDown;
        else
            element.PreviewKeyDown -= Element_PreviewKeyDown;
    }

    private static void Element_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        if (sender is not UIElement current) return;

        // If AutoSuggestBox drop-down is open, let it confirm selection first
        if (current is AutoSuggestBox suggestBox && suggestBox.IsSuggestionListOpen)
            return;

        var cmd = GetExecuteCommandOnEnter(current);
        var next = GetNextTarget(current);

        if (cmd != null && cmd.CanExecute(null))
        {
            cmd.Execute(null);
        }

        if (next != null)
        {
            FocusControl(next);
            e.Handled = true;
        }
        else if (cmd != null)
        {
            e.Handled = true;
        }
        else if (current is FrameworkElement fe)
        {
            fe.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
            e.Handled = true;
        }
    }

    public static void FocusControl(UIElement element)
    {
        element.Focus();
        if (element is System.Windows.Controls.TextBox tb)
            tb.SelectAll();
    }
}
