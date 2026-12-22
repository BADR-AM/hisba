using BuffetManager.Core.Models;
using BuffetManager.Core.Services;

namespace BuffetManager.App.Services;

public static class ScanLineMappingHelper
{
    public static (PricingMode PricingMode, int UnitsPerPack, decimal UnitSellPrice) ResolveScannedLinePricing(
        ScannedInvoiceLine sLine,
        CatalogItem? cat,
        bool isExpenseOnly)
    {
        if (isExpenseOnly || sLine.IsLikelyConsumable)
            return (PricingMode.ConsumableZero, 1, 0m);

        if (sLine.HandwrittenTotalSellValue is > 0)
        {
            var totalHandwritten = sLine.HandwrittenTotalSellValue.Value;
            var units = cat?.PricingMode == PricingMode.UnitBased
                ? Math.Max(1, cat.UnitsPerPack)
                : Math.Max(1, sLine.DetectedUnitsPerPack);

            var unitSellCandidate = (units > 1 && sLine.Quantity > 0)
                ? Math.Round(totalHandwritten / (sLine.Quantity * units), 2)
                : 0m;

            bool fitsUnitBased = units > 1 && sLine.Quantity > 0 &&
                Math.Abs(Math.Round(unitSellCandidate * units * sLine.Quantity, 2) - totalHandwritten) <= 0.05m;

            if (fitsUnitBased)
                return (PricingMode.UnitBased, units, unitSellCandidate);

            var directSell = sLine.Quantity > 0
                ? Math.Round(totalHandwritten / sLine.Quantity, 2)
                : totalHandwritten;
            return (PricingMode.DirectPrice, 1, directSell);
        }

        if (cat != null)
        {
            var sell = cat.PricingMode == PricingMode.DirectPrice
                ? cat.DefaultSellPrice
                : cat.DefaultUnitSellPrice;
            return (cat.PricingMode, Math.Max(1, cat.UnitsPerPack), sell);
        }

        return (PricingMode.DirectPrice, Math.Max(1, sLine.DetectedUnitsPerPack), 0m);
    }
}
