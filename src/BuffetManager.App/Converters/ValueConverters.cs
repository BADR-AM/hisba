using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using BuffetManager.Core.Models;

namespace BuffetManager.App.Converters;

public class CurrencyConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        decimal d = value switch
        {
            decimal m => m,
            double db => (decimal)db,
            _ => 0m
        };
        // وضع إشارة السالب قبل الرقم في سياق LTR داخل النص العربي مع ضمان الأرقام الإنجليزية 0-9
        return d < 0
            ? $"\u200E-{Math.Abs(d).ToString("N2", CultureInfo.InvariantCulture)} ج.م"
            : $"\u200E{d.ToString("N2", CultureInfo.InvariantCulture)} ج.م";
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public class PlainDecimalConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is decimal d)
            return d.ToString("N2", CultureInfo.InvariantCulture);
        return "0.00";
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (decimal.TryParse(value?.ToString()?.Replace(",", ""), NumberStyles.Any, CultureInfo.InvariantCulture, out var res))
            return res;
        if (decimal.TryParse(value?.ToString(), NumberStyles.Any, culture, out var res2))
            return res2;
        return 0m;
    }
}

public class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool flag = value is bool b && b;
        if (Invert) flag = !flag;
        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public class InvertBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        !(value is bool b && b);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public class NullOrEmptyToVisibilityConverter : IValueConverter
{
    public bool ShowWhenNotEmpty { get; set; } = true;

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool hasVal = value != null && !string.IsNullOrWhiteSpace(value.ToString());
        if (!ShowWhenNotEmpty) hasVal = !hasVal;
        return hasVal ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public class PositiveNegativeBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush PositiveBrush = new(Color.FromRgb(0x10, 0xB9, 0x81));
    private static readonly SolidColorBrush NegativeBrush = new(Color.FromRgb(0xEF, 0x44, 0x44));

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is decimal d)
            return d >= 0 ? PositiveBrush : NegativeBrush;
        return PositiveBrush;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public class EnumToArabicConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        return value switch
        {
            InvoiceSourceType.Gameya => "فاتورة جمعية (آجل)",
            InvoiceSourceType.ExternalGoods => "فاتورة خارجية - بضاعة (فوري)",
            InvoiceSourceType.ExternalExpense => "مصروف تشغيلي خارجي (فوري)",
            PricingMode.UnitBased => "بالوحدة الفرعية",
            PricingMode.DirectPrice => "سعر مباشر",
            PricingMode.ConsumableZero => "خامة بدون تربيح (0)",
            ReturnSourceType.Gameya => "مرتجع للجمعية",
            ReturnSourceType.External => "مرتجع لمورد خارجي",
            ReturnSourceType.WasteOrDamage => "تالف / هالك",
            PendingScanStatus.Queued => "في الانتظار",
            PendingScanStatus.Processing => "جاري المعالجة",
            PendingScanStatus.NeedsReview => "جاهز للمراجعة",
            PendingScanStatus.Completed => "مكتمل",
            PendingScanStatus.Failed => "بانتظار الإنترنت / إعادة",
            _ => value?.ToString() ?? string.Empty
        };
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
