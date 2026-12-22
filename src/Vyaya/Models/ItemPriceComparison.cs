using System.Globalization;

namespace Vyaya.Models;

public static class ItemPriceUnits
{
    public const string Gram = "g";
    public const string Kilogram = "kg";
    public const string Milliliter = "ml";
    public const string Liter = "L";
    public const string Pieces = "pcs";
    public const string Pack = "pack";
    public const string Dozen = "dozen";

    public static readonly IReadOnlyList<string> All = new[]
    {
        Gram, Kilogram, Milliliter, Liter, Pieces, Pack, Dozen
    };

    public static string NormalizeUnit(string? unit)
    {
        if (string.IsNullOrWhiteSpace(unit))
            return Gram;

        return unit.Trim().ToLowerInvariant() switch
        {
            "g" or "gm" or "gms" or "gram" or "grams" => Gram,
            "kg" or "kgs" or "kilo" or "kilogram" or "kilograms" => Kilogram,
            "ml" or "milliliter" or "milliliters" or "millilitre" or "millilitres" => Milliliter,
            "l" or "lt" or "ltr" or "liter" or "liters" or "litre" or "litres" => Liter,
            "pc" or "pcs" or "piece" or "pieces" or "unit" or "units" or "ea" or "each" => Pieces,
            "pack" or "pkt" or "packet" or "box" or "bag" or "pouch" or "bottle" => Pack,
            "dz" or "doz" or "dozen" or "dozens" => Dozen,
            _ => unit.Trim()
        };
    }

    public static string FormatRupees(decimal amount)
    {
        var culture = new CultureInfo("en-IN");
        return amount % 1 == 0
            ? $"₹{amount.ToString("N0", culture)}"
            : $"₹{amount.ToString("N2", culture)}";
    }

    public static string FormatQuantity(decimal quantity, string unit)
    {
        var qtyStr = quantity % 1 == 0
            ? quantity.ToString("0", CultureInfo.InvariantCulture)
            : quantity.ToString("0.##", CultureInfo.InvariantCulture);
        return $"{qtyStr} {unit}";
    }
}

public class ItemPriceEntryDraft
{
    public Guid DraftId { get; set; } = Guid.NewGuid();
    public string ItemName { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public string Unit { get; set; } = ItemPriceUnits.Gram;
    public decimal Price { get; set; }
    public string? Category { get; set; }

    public string FormattedQuantity => ItemPriceUnits.FormatQuantity(Quantity, Unit);
    public string FormattedPrice => ItemPriceUnits.FormatRupees(Price);
    public string SummaryLine => $"{ItemName} ({FormattedQuantity}) — {FormattedPrice}";
}

public class StorePriceQuote
{
    public int ItemPriceId { get; set; }
    public int ItemId { get; set; }
    public string ItemName { get; set; } = string.Empty;
    public int StoreId { get; set; }
    public string StoreName { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public string Unit { get; set; } = ItemPriceUnits.Gram;
    public decimal Price { get; set; }
    public decimal? NormalizedUnitPrice { get; set; }
    public string? NormalizedUnitLabel { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public bool IsBestDeal { get; set; }
    public bool IsRateComparison { get; set; }
    public decimal? DeltaFromBest { get; set; }
    public string? DeltaLabel { get; set; }
    public int Rank { get; set; }

    public string FormattedQuantity => ItemPriceUnits.FormatQuantity(Quantity, Unit);
    public string FormattedPrice => ItemPriceUnits.FormatRupees(Price);
    public string FormattedRate => NormalizedUnitPrice.HasValue && !string.IsNullOrWhiteSpace(NormalizedUnitLabel)
        ? $"{ItemPriceUnits.FormatRupees(NormalizedUnitPrice.Value)}/{NormalizedUnitLabel}"
        : string.Empty;
    public string FormattedUpdatedDate => UpdatedAtUtc.ToLocalTime().ToString("dd MMM yyyy", CultureInfo.InvariantCulture);
    public bool HasRate => !string.IsNullOrEmpty(FormattedRate);
    public bool HasDelta => !string.IsNullOrEmpty(DeltaLabel);
}

public class ItemComparisonSummary
{
    public int ItemId { get; set; }
    public string ItemName { get; set; } = string.Empty;
    public string DefaultUnit { get; set; } = ItemPriceUnits.Gram;
    public string? Category { get; set; }
    public bool CanCompare { get; set; }
    public bool IsRateComparison { get; set; }
    public bool IsMixedUnitWarning { get; set; }
    public StorePriceQuote? BestQuote { get; set; }
    public decimal SavingsAmount { get; set; }
    public string? SavingsBadgeText { get; set; }
    public string? BestDealLine { get; set; }
    public List<StorePriceQuote> Quotes { get; set; } = new();

    public bool HasMultipleStores => Quotes.Count > 1;
    public bool HasSavingsBadge => !string.IsNullOrEmpty(SavingsBadgeText);
    public int StoreCount => Quotes.Count;
    public string StoreCountText => Quotes.Count == 1 ? "1 store" : $"{Quotes.Count} stores";
}

public class PriceTrackerOverview
{
    public int TotalItems { get; set; }
    public int TotalStores { get; set; }
    public int TotalPriceRecords { get; set; }
    public int MultiStoreItems { get; set; }
    public decimal TotalPotentialSavings { get; set; }
    public string FormattedTotalSavings => ItemPriceUnits.FormatRupees(TotalPotentialSavings);
    public List<string> StoreNames { get; set; } = new();
    public List<ItemComparisonSummary> Items { get; set; } = new();
}
