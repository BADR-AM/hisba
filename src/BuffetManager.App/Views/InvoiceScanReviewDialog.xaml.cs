using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using BuffetManager.App.ViewModels;
using BuffetManager.Core.Models;
using Wpf.Ui.Controls;

namespace BuffetManager.App.Views;

public partial class InvoiceScanReviewDialog : FluentWindow
{
    private readonly InvoiceScanReviewViewModel _vm;
    private Point _lastDragPoint;
    private bool _isDragging;

    public InvoiceScanReviewDialog(InvoiceScanReviewViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();
        ImportSelectColumn.Visibility = _vm.IsCatalogImportMode ? Visibility.Visible : Visibility.Collapsed;
        CategorySelectColumn.Visibility = _vm.IsCatalogImportMode ? Visibility.Visible : Visibility.Collapsed;
        QtyColumn.Visibility = _vm.IsCatalogImportMode ? Visibility.Collapsed : Visibility.Visible;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Cancel_Click(this, new RoutedEventArgs());
                e.Handled = true;
            }
        };
        Closed += (_, _) => _vm.Dispose();
        LoadPreviewImage();
    }

    private void LoadPreviewImage()
    {
        if (string.IsNullOrWhiteSpace(_vm.ImagePath) || !File.Exists(_vm.ImagePath))
            return;

        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(_vm.ImagePath, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            InvoiceImageControl.Source = bmp;
        }
        catch
        {
            // Ignore preview load error if non-image attachment
        }
    }

    private void ImageViewport_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        var factor = e.Delta > 0 ? 1.15 : 1.0 / 1.15;
        var next = Math.Clamp(ImgScale.ScaleX * factor, 0.5, 5.0);
        ImgScale.ScaleX = next;
        ImgScale.ScaleY = next;
        e.Handled = true;
    }

    private void ImageViewport_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _isDragging = true;
        _lastDragPoint = e.GetPosition(ImageViewport);
        ImageViewport.CaptureMouse();
    }

    private void ImageViewport_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDragging) return;
        var current = e.GetPosition(ImageViewport);
        var delta = current - _lastDragPoint;
        ImgTranslate.X += delta.X;
        ImgTranslate.Y += delta.Y;
        _lastDragPoint = current;
    }

    private void ImageViewport_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _isDragging = false;
        ImageViewport.ReleaseMouseCapture();
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs e)
    {
        var next = Math.Clamp(ImgScale.ScaleX * 1.2, 0.5, 5.0);
        ImgScale.ScaleX = next;
        ImgScale.ScaleY = next;
    }

    private void ZoomOut_Click(object sender, RoutedEventArgs e)
    {
        var next = Math.Clamp(ImgScale.ScaleX / 1.2, 0.5, 5.0);
        ImgScale.ScaleX = next;
        ImgScale.ScaleY = next;
    }

    private void Rotate90_Click(object sender, RoutedEventArgs e)
    {
        ImgRotate.Angle = (ImgRotate.Angle + 90) % 360;
    }

    private void ResetView_Click(object sender, RoutedEventArgs e)
    {
        ImgScale.ScaleX = 1;
        ImgScale.ScaleY = 1;
        ImgRotate.Angle = 0;
        ImgTranslate.X = 0;
        ImgTranslate.Y = 0;
    }

    private void OpenLinkButton_Click(object sender, RoutedEventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            LinkCatalogSuggestBox.ItemsSource = _vm.FilterCatalogForLink(_vm.LinkSearchText);
            LinkCatalogSuggestBox.Focus();
        });
    }

    private void LinkCatalogSuggestBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
        {
            sender.ItemsSource = _vm.FilterCatalogForLink(sender.Text);
        }
    }

    private void LinkCatalogSuggestBox_SuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        if (args.SelectedItem is CatalogItem cat)
        {
            _vm.ApplyCatalogLink(cat);
        }
    }

    public bool DirectSaveRequested { get; private set; }
    private bool _isImagePaneCollapsed;

    private void ToggleImagePane_Click(object sender, RoutedEventArgs e)
    {
        _isImagePaneCollapsed = !_isImagePaneCollapsed;
        ImagePaneBorder.Visibility = _isImagePaneCollapsed ? Visibility.Collapsed : Visibility.Visible;
        ImageColumn.Width = _isImagePaneCollapsed ? new GridLength(0) : new GridLength(0.88, GridUnitType.Star);
        ImageSplitterColumn.Width = _isImagePaneCollapsed ? new GridLength(0) : new GridLength(12);
        ToggleImagePaneBtn.Content = _isImagePaneCollapsed ? "عرض الصورة" : "إخفاء الصورة";
    }

    private void DirectSaveNow_Click(object sender, RoutedEventArgs e)
    {
        if (!ValidateReadyToProceed()) return;
        DirectSaveRequested = true;
        DialogResult = true;
        Close();
    }

    private bool ValidateReadyToProceed()
    {
        if (_vm.IsCatalogImportMode)
        {
            if (!_vm.Lines.Any(l => l.IncludeInCatalog && !string.IsNullOrWhiteSpace(l.ItemName)))
            {
                System.Windows.MessageBox.Show(
                    "يرجى تحديد صنف واحد على الأقل للاستيراد إلى الكتالوج.",
                    "استيراد للكتالوج",
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Information,
                    System.Windows.MessageBoxResult.OK,
                    System.Windows.MessageBoxOptions.RtlReading | System.Windows.MessageBoxOptions.RightAlign);
                return false;
            }
            return true;
        }

        if (_vm.HasTotalMismatchAlert && !_vm.MismatchAcknowledged)
        {
            System.Windows.MessageBox.Show(
                $"يوجد فرق رقمي بين مجموع البنود والإجمالي المكتوب على الفاتورة:\n{_vm.TotalMismatchMessage}\n\nراجع الأرقام أو فعّل خيار «متابعة رغم فرق المجموع» للمتابعة.",
                "تحقق من الإجماليات",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Warning,
                System.Windows.MessageBoxResult.OK,
                System.Windows.MessageBoxOptions.RtlReading | System.Windows.MessageBoxOptions.RightAlign);
            return false;
        }

        return true;
    }

    private void ApproveAndTransfer_Click(object sender, RoutedEventArgs e)
    {
        if (!ValidateReadyToProceed()) return;
        DirectSaveRequested = false;
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
