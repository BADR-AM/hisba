using System.Globalization;
using System.Windows.Data;
using BuffetManager.App.Converters;
using BuffetManager.App.Services;
using BuffetManager.Core.Models;
using BuffetManager.Core.Services;

namespace BuffetManager.App.Tests;

public class AppConvertersAndHelpersTests
{
    [Fact]
    public void CurrencyConverter_FormatsPositiveNegativeAndSignedWithLriIsolateAndEuropeanDigits()
    {
        var conv = new CurrencyConverter();
        var pos = conv.Convert(125.5m, typeof(string), null!, CultureInfo.GetCultureInfo("ar-EG")) as string;
        var neg = conv.Convert(-42.25m, typeof(string), null!, CultureInfo.GetCultureInfo("ar-EG")) as string;
        var signedPos = conv.Convert(125.5m, typeof(string), "signed", CultureInfo.GetCultureInfo("ar-EG")) as string;

        Assert.Equal("\u2066125.50\u2069 ج.م", pos);
        Assert.Equal("\u2066-42.25\u2069 ج.م", neg);
        Assert.Equal("\u2066+125.50\u2069 ج.م", signedPos);
    }

    [Fact]
    public void EnumToArabicConverter_TranslatesThermalPrinterConnectionTypes()
    {
        var conv = new EnumToArabicConverter();
        var arCulture = CultureInfo.GetCultureInfo("ar-EG");

        var preview = conv.Convert(ThermalPrinterConnectionType.PreviewOnly, typeof(string), null!, arCulture) as string;
        var net = conv.Convert(ThermalPrinterConnectionType.NetworkTcp, typeof(string), null!, arCulture) as string;

        Assert.Contains("معاينة", preview);
        Assert.Contains("TCP/IP", net);
    }

    [Fact]
    public void CurrencyConverter_HandlesNonFiniteDoublesAndIntegerTypesSafely()
    {
        var conv = new CurrencyConverter();
        var ar = CultureInfo.GetCultureInfo("ar-EG");

        Assert.Equal("\u20660.00\u2069 ج.م", conv.Convert(double.NaN, typeof(string), null!, ar));
        Assert.Equal("\u20660.00\u2069 ج.م", conv.Convert(double.PositiveInfinity, typeof(string), null!, ar));
        Assert.Equal("\u20660.00\u2069 ج.م", conv.Convert(double.NegativeInfinity, typeof(string), null!, ar));
        Assert.Equal("\u20660.00\u2069 ج.م", conv.Convert((double)decimal.MaxValue, typeof(string), null!, ar));
        Assert.Equal("\u20660.00\u2069 ج.م", conv.Convert((float)decimal.MaxValue, typeof(string), null!, ar));
        Assert.Equal("\u206650.00\u2069 ج.م", conv.Convert(50, typeof(string), null!, ar));
        Assert.Equal("\u2066-20.00\u2069 ج.م", conv.Convert(-20L, typeof(string), null!, ar));
        Assert.Equal("\u206612.50\u2069 ج.م", conv.Convert(12.5f, typeof(string), null!, ar));
    }

    [Fact]
    public void ConfigureProcessCulture_SetsIsoNumericDatePatterns_AndAsciiDigits()
    {
        App.ConfigureProcessCultureAndNumberSubstitution();
        var fmt = CultureInfo.CurrentCulture.DateTimeFormat;
        Assert.Equal("yyyy-MM-dd", fmt.ShortDatePattern);
        Assert.Equal("yyyy-MM-dd", fmt.LongDatePattern);
        Assert.Equal("yyyy-MM-dd HH:mm", fmt.FullDateTimePattern);
        Assert.Equal("yyyy-MM", fmt.YearMonthPattern);
        Assert.Equal(new[] { "0", "1", "2", "3", "4", "5", "6", "7", "8", "9" },
            CultureInfo.CurrentCulture.NumberFormat.NativeDigits);
    }

    [Fact]
    public void MotionBehaviors_ReducedMotion_UpdatesStateAndNotifiesListeners()
    {
        bool prev = BuffetManager.App.Helpers.MotionBehaviors.IsReducedMotion;
        int fired = 0;
        void Handler() => fired++;

        BuffetManager.App.Helpers.MotionBehaviors.ReducedMotionChanged += Handler;
        try
        {
            BuffetManager.App.Helpers.MotionBehaviors.SetReducedMotion(!prev);
            Assert.Equal(!prev, BuffetManager.App.Helpers.MotionBehaviors.IsReducedMotion);
            Assert.Equal(1, fired);

            // Setting same value should not fire again
            BuffetManager.App.Helpers.MotionBehaviors.SetReducedMotion(!prev);
            Assert.Equal(1, fired);
        }
        finally
        {
            BuffetManager.App.Helpers.MotionBehaviors.SetReducedMotion(prev);
            BuffetManager.App.Helpers.MotionBehaviors.ReducedMotionChanged -= Handler;
        }
    }

    [Fact]
    public void EmbeddedLottieAssets_ParseCleanlyWithSkottie()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        string? animDir = null;
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "BuffetManager.App", "Resources", "Animations");
            if (Directory.Exists(candidate))
            {
                animDir = candidate;
                break;
            }
            dir = dir.Parent;
        }
        Assert.NotNull(animDir);

        var jsonFiles = Directory.GetFiles(animDir!, "*.json");
        Assert.NotEmpty(jsonFiles);

        foreach (var file in jsonFiles)
        {
            using var fs = File.OpenRead(file);
            var ok = SkiaSharp.Skottie.Animation.TryCreate(fs, out var anim);
            Assert.True(ok, $"Failed parsing Lottie animation: {Path.GetFileName(file)}");
            Assert.NotNull(anim);
            using (anim)
            {
                Assert.True(anim!.Duration > TimeSpan.Zero, $"Zero duration: {Path.GetFileName(file)}");
                Assert.True(anim.Size.Width > 0 && anim.Size.Height > 0, $"Invalid size: {Path.GetFileName(file)}");
            }
        }
    }

    [Fact]
    public void PlainDecimalConverter_NormalizesArabicDigits_AndReturnsDoNothingForInvalidInt()
    {
        var conv = new PlainDecimalConverter();
        var arCulture = CultureInfo.GetCultureInfo("ar-EG");

        Assert.Equal(123.5m, conv.ConvertBack("١٢٣٫٥", typeof(decimal), null!, arCulture));
        Assert.Equal(15, conv.ConvertBack("١٥", typeof(int), null!, arCulture));
        Assert.Equal(0m, conv.ConvertBack("", typeof(decimal), null!, arCulture));
        Assert.Null(conv.ConvertBack("", typeof(decimal?), null!, arCulture));
        Assert.Same(Binding.DoNothing, conv.ConvertBack("abc", typeof(int), null!, arCulture));
        Assert.Same(Binding.DoNothing, conv.ConvertBack("12.34", typeof(int), null!, arCulture));
        Assert.Same(Binding.DoNothing, conv.ConvertBack("xyz", typeof(decimal), null!, arCulture));
    }

    [Fact]
    public void ScanLineMappingHelper_ResolvesUnitBasedDecimal_Consumable_AndFallbacks()
    {
        var catalogItem = new CatalogItem
        {
            Id = 10,
            Name = "شيبسي",
            PricingMode = PricingMode.UnitBased,
            UnitsPerPack = 12,
            DefaultUnitSellPrice = 5m,
            DefaultSellPrice = 60m
        };

        // Exact handwritten unit-based decimal fit: 2 * 12 * 12.50 = 300
        var unitLine = new ScannedInvoiceLine
        {
            ItemName = "شيبسي",
            Quantity = 2m,
            HandwrittenTotalSellValue = 300m,
            DetectedUnitsPerPack = 12
        };
        var (m1, u1, p1) = ScanLineMappingHelper.ResolveScannedLinePricing(unitLine, catalogItem, isExpenseOnly: false);
        Assert.Equal(PricingMode.UnitBased, m1);
        Assert.Equal(12, u1);
        Assert.Equal(12.5m, p1);

        // Non-divisible handwritten sell value falls back to DirectPrice per pack (130 / 24 = 5.42 -> 5.42 * 24 = 130.08, diff > 0.05)
        var directLine = new ScannedInvoiceLine
        {
            ItemName = "شيبسي",
            Quantity = 2m,
            HandwrittenTotalSellValue = 130m,
            DetectedUnitsPerPack = 12
        };
        var (m2, u2, p2) = ScanLineMappingHelper.ResolveScannedLinePricing(directLine, catalogItem, isExpenseOnly: false);
        Assert.Equal(PricingMode.DirectPrice, m2);
        Assert.Equal(1, u2);
        Assert.Equal(65m, p2);

        // Expense-only or consumable forces ConsumableZero
        var (m3, u3, p3) = ScanLineMappingHelper.ResolveScannedLinePricing(unitLine, catalogItem, isExpenseOnly: true);
        Assert.Equal(PricingMode.ConsumableZero, m3);
        Assert.Equal(1, u3);
        Assert.Equal(0m, p3);
    }

    [Fact]
    public async Task AppUpdateService_And_FirewallHelper_ExposeExpectedMetadata()
    {
        var updater = new AppUpdateService();
        Assert.False(string.IsNullOrWhiteSpace(updater.CurrentVersion));
        Assert.False(updater.IsVelopackInstalled);
        Assert.True(updater.IsPortableInstallation);

        Assert.Equal("Hisba Local Sync Port 8080", FirewallHelper.GetPortRuleName(8080));
        // Just confirm async check returns cleanly without throwing or blocking
        _ = await FirewallHelper.IsPortAllowedAsync(59999);
    }

    [Fact]
    public void PlainDecimalConverter_PreservesInProgressDecimalTyping()
    {
        var conv = new PlainDecimalConverter();
        Assert.Same(System.Windows.Data.Binding.DoNothing, conv.ConvertBack("12.", typeof(decimal), null!, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Same(System.Windows.Data.Binding.DoNothing, conv.ConvertBack("١٢٫", typeof(decimal), null!, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Same(System.Windows.Data.Binding.DoNothing, conv.ConvertBack("-", typeof(decimal), null!, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(12.5m, conv.ConvertBack("١٢٫٥", typeof(decimal), null!, System.Globalization.CultureInfo.InvariantCulture));
    }
}
