using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using BuffetManager.Core.Models;
using BuffetManager.Core.Services;

namespace BuffetManager.App.Converters;

public class CurrencyConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        const double maxSafeDecimalDouble = 7.9e28d;
        const float maxSafeDecimalFloat = 7.9e28f;
        decimal d = value switch
        {
            decimal m => m,
            double db => double.IsFinite(db) && Math.Abs(db) <= maxSafeDecimalDouble ? (decimal)db : 0m,
            float f => float.IsFinite(f) && Math.Abs(f) <= maxSafeDecimalFloat ? (decimal)f : 0m,
            int i => i,
            long l => l,
            _ => 0m
        };
        bool showPlus = string.Equals(parameter as string, "signed", StringComparison.OrdinalIgnoreCase);
        // عزل الرقم وإشارته بـ Unicode LRI/PDI (\u2066...\u2069) لمنع انفصال الإشارة في سياق RTL
        var numStr = Math.Abs(d).ToString("N2", CultureInfo.InvariantCulture);
        if (d < 0)
            return $"\u2066-{numStr}\u2069 ج.م";
        if (showPlus && d > 0)
            return $"\u2066+{numStr}\u2069 ج.م";
        return $"\u2066{numStr}\u2069 ج.م";
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public class PlainDecimalConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is decimal d)
            return d.ToString("0.##", CultureInfo.InvariantCulture);
        if (value is int i)
            return i.ToString(CultureInfo.InvariantCulture);
        return "0";
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var raw = value?.ToString()?.Trim();
        if (string.IsNullOrEmpty(raw))
            return targetType == typeof(decimal?) ? null! : 0m;

        // Normalize Arabic-Indic digits to ASCII
        var normalized = new char[raw.Length];
        for (int idx = 0; idx < raw.Length; idx++)
        {
            char ch = raw[idx];
            if (ch is >= '\u0660' and <= '\u0669')
                normalized[idx] = (char)('0' + (ch - '\u0660'));
            else if (ch is >= '\u06F0' and <= '\u06F9')
                normalized[idx] = (char)('0' + (ch - '\u06F0'));
            else if (ch is '٫' or '،')
                normalized[idx] = '.';
            else
                normalized[idx] = ch;
        }
        var clean = new string(normalized).Replace(",", "");

        if (clean.EndsWith('.') || clean is "-" or "-.")
            return Binding.DoNothing;

        if (targetType == typeof(int) || targetType == typeof(int?))
        {
            if (int.TryParse(clean, NumberStyles.Integer, CultureInfo.InvariantCulture, out var intRes))
                return intRes;
            return targetType == typeof(int?) ? null! : Binding.DoNothing;
        }

        if (decimal.TryParse(clean, NumberStyles.Any, CultureInfo.InvariantCulture, out var res))
            return res;
        if (decimal.TryParse(clean, NumberStyles.Any, culture, out var res2))
            return res2;
        return Binding.DoNothing;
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
    private static readonly SolidColorBrush PositiveFallback = new(Color.FromRgb(0x34, 0xD3, 0x99));
    private static readonly SolidColorBrush NegativeFallback = new(Color.FromRgb(0xF8, 0x71, 0x71));

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool isPositive = value is not decimal d || d >= 0;
        var key = isPositive ? "AccentGreenBrush" : "AccentRedBrush";
        if (Application.Current?.TryFindResource(key) is Brush dynamicBrush)
            return dynamicBrush;
        return isPositive ? PositiveFallback : NegativeFallback;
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
            ThermalPrinterConnectionType.PreviewOnly => "معاينة على الشاشة فقط (بدون طابعة)",
            ThermalPrinterConnectionType.NetworkTcp => "طابعة شبكية (TCP/IP)",
            ThermalPrinterConnectionType.SerialCom => "منفذ تسلسلي (COM / RS232)",
            ThermalPrinterConnectionType.SharedOrUsbPath => "طابعة ويندوز مشتركة / USB",
            _ => value?.ToString() ?? string.Empty
        };
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public class RelativeTimeArabicConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is DateTime dt)
        {
            if (string.Equals(parameter as string, "Utc", StringComparison.OrdinalIgnoreCase) &&
                dt.Kind == DateTimeKind.Unspecified)
            {
                dt = DateTime.SpecifyKind(dt, DateTimeKind.Utc);
            }
            return BuffetManager.Core.Services.ArabicTimeFormatter.ToRelativeArabic(dt);
        }
        if (value is DateTimeOffset dto)
            return BuffetManager.Core.Services.ArabicTimeFormatter.ToRelativeArabic(dto.LocalDateTime);
        return string.Empty;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
