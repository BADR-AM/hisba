using System.Globalization;
using System.Text;
using Humanizer;

namespace BuffetManager.Core.Services;

/// <summary>
/// تنسيق التواريخ والأزمنة باللغة العربية الطبيعية (Humanizer) مع ضمان استخدام الأرقام 0-9 دائماً.
/// </summary>
public static class ArabicTimeFormatter
{
    private static readonly CultureInfo ArabicEuropeanDigitsCulture = CreateCulture();

    private static CultureInfo CreateCulture()
    {
        var c = (CultureInfo)new CultureInfo("ar").Clone();
        c.NumberFormat.NativeDigits = ["0", "1", "2", "3", "4", "5", "6", "7", "8", "9"];
        c.NumberFormat.DigitSubstitution = DigitShapes.None;
        return c;
    }

    public static string ToRelativeArabic(DateTime dateTime, DateTime? compareAgainst = null)
    {
        bool isUtc = dateTime.Kind == DateTimeKind.Utc;
        DateTime refTime = compareAgainst ?? (isUtc ? DateTime.UtcNow : DateTime.Now);
        string raw = dateTime.Humanize(utcDate: isUtc, dateToCompareAgainst: refTime, culture: ArabicEuropeanDigitsCulture);
        return EnforceEuropeanDigits(raw);
    }

    public static string ToRelativeWithTimestamp(DateTime localTime, string format = "yyyy-MM-dd HH:mm")
    {
        var rel = ToRelativeArabic(localTime.Kind == DateTimeKind.Utc ? localTime.ToLocalTime() : localTime);
        var exact = (localTime.Kind == DateTimeKind.Utc ? localTime.ToLocalTime() : localTime)
            .ToString(format, CultureInfo.InvariantCulture);
        return $"{rel} ({exact})";
    }

    public static string EnforceEuropeanDigits(string input)
    {
        if (string.IsNullOrEmpty(input))
            return string.Empty;

        var sb = new StringBuilder(input.Length);
        foreach (var ch in input)
        {
            if (ch is >= '٠' and <= '٩')
                sb.Append((char)('0' + (ch - '٠')));
            else if (ch is >= '۰' and <= '۹')
                sb.Append((char)('0' + (ch - '۰')));
            else
                sb.Append(ch);
        }
        return sb.ToString();
    }
}
