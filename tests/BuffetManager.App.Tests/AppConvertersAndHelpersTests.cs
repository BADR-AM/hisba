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
}
