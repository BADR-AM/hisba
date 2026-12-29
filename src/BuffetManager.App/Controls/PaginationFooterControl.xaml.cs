using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace BuffetManager.App.Controls;

public partial class PaginationFooterControl : UserControl
{
    public static readonly DependencyProperty SummaryTextProperty =
        DependencyProperty.Register(nameof(SummaryText), typeof(string), typeof(PaginationFooterControl), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty CanGoPrevProperty =
        DependencyProperty.Register(nameof(CanGoPrev), typeof(bool), typeof(PaginationFooterControl), new PropertyMetadata(false));

    public static readonly DependencyProperty CanGoNextProperty =
        DependencyProperty.Register(nameof(CanGoNext), typeof(bool), typeof(PaginationFooterControl), new PropertyMetadata(false));

    public static readonly DependencyProperty PreviousCommandProperty =
        DependencyProperty.Register(nameof(PreviousCommand), typeof(ICommand), typeof(PaginationFooterControl), new PropertyMetadata(null));

    public static readonly DependencyProperty NextCommandProperty =
        DependencyProperty.Register(nameof(NextCommand), typeof(ICommand), typeof(PaginationFooterControl), new PropertyMetadata(null));

    public static readonly DependencyProperty ShowAllOptionVisibleProperty =
        DependencyProperty.Register(nameof(ShowAllOptionVisible), typeof(bool), typeof(PaginationFooterControl), new PropertyMetadata(false));

    public static readonly DependencyProperty ShowAllLabelProperty =
        DependencyProperty.Register(nameof(ShowAllLabel), typeof(string), typeof(PaginationFooterControl), new PropertyMetadata("عرض الكل"));

    public static readonly DependencyProperty ShowAllCheckedProperty =
        DependencyProperty.Register(nameof(ShowAllChecked), typeof(bool), typeof(PaginationFooterControl),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public string SummaryText { get => (string)GetValue(SummaryTextProperty); set => SetValue(SummaryTextProperty, value); }
    public bool CanGoPrev { get => (bool)GetValue(CanGoPrevProperty); set => SetValue(CanGoPrevProperty, value); }
    public bool CanGoNext { get => (bool)GetValue(CanGoNextProperty); set => SetValue(CanGoNextProperty, value); }
    public ICommand? PreviousCommand { get => (ICommand?)GetValue(PreviousCommandProperty); set => SetValue(PreviousCommandProperty, value); }
    public ICommand? NextCommand { get => (ICommand?)GetValue(NextCommandProperty); set => SetValue(NextCommandProperty, value); }
    public bool ShowAllOptionVisible { get => (bool)GetValue(ShowAllOptionVisibleProperty); set => SetValue(ShowAllOptionVisibleProperty, value); }
    public string ShowAllLabel { get => (string)GetValue(ShowAllLabelProperty); set => SetValue(ShowAllLabelProperty, value); }
    public bool ShowAllChecked { get => (bool)GetValue(ShowAllCheckedProperty); set => SetValue(ShowAllCheckedProperty, value); }

    public PaginationFooterControl()
    {
        InitializeComponent();
    }
}
