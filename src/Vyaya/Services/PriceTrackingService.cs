using System.Text.RegularExpressions;
using Vyaya.Data;
using Vyaya.Models;

namespace Vyaya.Services;

public partial class PriceTrackingService : IPriceTrackingService
{
    private readonly IPriceTrackingRepository _repository;

    public event EventHandler? PricesChanged;

    public PriceTrackingService(IPriceTrackingRepository repository)
    {
        _repository = repository;
    }

    public async Task<(ItemPrice Record, bool WasUpdated)> RecordPriceAsync(
        string storeName,
        string itemName,
        decimal quantity,
        string unit,
        decimal price,
        string? category = null,
        Guid? sourceExpenseId = null)
    {
        var cleanStore = NormalizeDisplayName(storeName);
        var cleanItem = NormalizeDisplayName(itemName);

        if (string.IsNullOrWhiteSpace(cleanStore))
            throw new ArgumentException("Store name is required.", nameof(storeName));
        if (string.IsNullOrWhiteSpace(cleanItem))
            throw new ArgumentException("Item name is required.", nameof(itemName));
        if (quantity <= 0)
            throw new ArgumentOutOfRangeException(nameof(quantity), "Quantity must be greater than zero.");
        if (price <= 0)
            throw new ArgumentOutOfRangeException(nameof(price), "Price must be greater than zero.");

        var normalizedUnit = ItemPriceUnits.NormalizeUnit(unit);
        var storeKey = NormalizeKey(cleanStore);
        var itemKey = NormalizeKey(cleanItem);

        var store = await _repository.GetOrCreateStoreAsync(cleanStore, storeKey);
        var item = await _repository.GetOrCreateItemAsync(
            cleanItem,
            itemKey,
            normalizedUnit,
            string.IsNullOrWhiteSpace(category) ? null : category.Trim());

        var result = await _repository.UpsertPriceAsync(
            item.Id,
            store.Id,
            decimal.Round(quantity, 3),
            normalizedUnit,
            decimal.Round(price, 2),
            sourceExpenseId);

        PricesChanged?.Invoke(this, EventArgs.Empty);
        return result;
    }

    public async Task<(int InsertedCount, int UpdatedCount)> RecordPricesBatchAsync(
        string storeName,
        IEnumerable<ItemPriceEntryDraft> entries,
        string? defaultCategory = null,
        Guid? sourceExpenseId = null)
    {
        var list = entries
            .Where(e => !string.IsNullOrWhiteSpace(e.ItemName) && e.Quantity > 0 && e.Price > 0)
            .ToList();

        if (list.Count == 0)
            return (0, 0);

        var cleanStore = NormalizeDisplayName(storeName);
        if (string.IsNullOrWhiteSpace(cleanStore))
            throw new ArgumentException("Store name is required when saving item prices.", nameof(storeName));

        var store = await _repository.GetOrCreateStoreAsync(cleanStore, NormalizeKey(cleanStore));

        int inserted = 0;
        int updated = 0;

        foreach (var entry in list)
        {
            var cleanItem = NormalizeDisplayName(entry.ItemName);
            var normalizedUnit = ItemPriceUnits.NormalizeUnit(entry.Unit);
            var itemCategory = !string.IsNullOrWhiteSpace(entry.Category)
                ? entry.Category.Trim()
                : (string.IsNullOrWhiteSpace(defaultCategory) ? null : defaultCategory.Trim());

            var item = await _repository.GetOrCreateItemAsync(
                cleanItem,
                NormalizeKey(cleanItem),
                normalizedUnit,
                itemCategory);

            var (_, wasUpdated) = await _repository.UpsertPriceAsync(
                item.Id,
                store.Id,
                decimal.Round(entry.Quantity, 3),
                normalizedUnit,
                decimal.Round(entry.Price, 2),
                sourceExpenseId);

            if (wasUpdated)
                updated++;
            else
                inserted++;
        }

        PricesChanged?.Invoke(this, EventArgs.Empty);
        return (inserted, updated);
    }

    public async Task<PriceTrackerOverview> GetOverviewAsync(string? searchQuery = null, string? storeFilter = null)
    {
        var stores = await _repository.GetAllStoresAsync();
        var items = await _repository.GetAllItemsAsync();
        var prices = await _repository.GetAllPricesAsync();

        var storeMap = stores.ToDictionary(s => s.Id);
        var itemMap = items.ToDictionary(i => i.Id);

        var grouped = prices
            .Where(p => storeMap.ContainsKey(p.StoreId) && itemMap.ContainsKey(p.ItemId))
            .GroupBy(p => p.ItemId)
            .ToList();

        var summaries = new List<ItemComparisonSummary>();
        string query = searchQuery?.Trim().ToLowerInvariant() ?? string.Empty;
        bool hasStoreFilter = !string.IsNullOrWhiteSpace(storeFilter) &&
                              !string.Equals(storeFilter, "All", StringComparison.OrdinalIgnoreCase);

        foreach (var group in grouped)
        {
            var item = itemMap[group.Key];
            var allQuotesForItem = group
                .Select(p =>
                {
                    var store = storeMap[p.StoreId];
                    var (rate, rateLabel, _) = NormalizeUnitPrice(p.Price, p.Quantity, p.Unit);
                    return new StorePriceQuote
                    {
                        ItemPriceId = p.Id,
                        ItemId = item.Id,
                        ItemName = item.Name,
                        StoreId = store.Id,
                        StoreName = store.Name,
                        Quantity = p.Quantity,
                        Unit = p.Unit,
                        Price = p.Price,
                        NormalizedUnitPrice = rate,
                        NormalizedUnitLabel = rateLabel,
                        UpdatedAtUtc = p.UpdatedAtUtc
                    };
                })
                .ToList();

            var summary = BuildComparisonSummary(item, allQuotesForItem);

            // Apply store filter (keep entire comparison card if store appears on it so user still sees cheaper options!)
            if (hasStoreFilter &&
                !summary.Quotes.Any(q => string.Equals(q.StoreName, storeFilter, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            // Apply search filter (matches item name, category, or any store name)
            if (!string.IsNullOrEmpty(query))
            {
                bool matchesItem = item.Name.ToLowerInvariant().Contains(query) ||
                                   (!string.IsNullOrEmpty(item.Category) && item.Category.ToLowerInvariant().Contains(query)) ||
                                   summary.Quotes.Any(q => q.StoreName.ToLowerInvariant().Contains(query));
                if (!matchesItem)
                    continue;
            }

            summaries.Add(summary);
        }

        // Sort: multi-store items with biggest savings first, then alphabetical
        var ordered = summaries
            .OrderByDescending(s => s.HasMultipleStores)
            .ThenByDescending(s => s.SavingsAmount)
            .ThenBy(s => s.ItemName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new PriceTrackerOverview
        {
            TotalItems = grouped.Count,
            TotalStores = stores.Count(s => prices.Any(p => p.StoreId == s.Id)),
            TotalPriceRecords = prices.Count,
            MultiStoreItems = summaries.Count(s => s.HasMultipleStores),
            TotalPotentialSavings = summaries
                .Where(s => s.CanCompare && !s.IsRateComparison && s.SavingsAmount > 0)
                .Sum(s => s.SavingsAmount),
            StoreNames = stores
                .Where(s => prices.Any(p => p.StoreId == s.Id))
                .Select(s => s.Name)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList(),
            Items = ordered
        };
    }

    public async Task<List<Store>> GetStoreSuggestionsAsync(string? query = null)
    {
        var stores = await _repository.GetAllStoresAsync();
        if (string.IsNullOrWhiteSpace(query))
            return stores;

        var key = query.Trim().ToLowerInvariant();
        return stores
            .Where(s => s.NormalizedName.Contains(key))
            .OrderByDescending(s => s.NormalizedName.StartsWith(key))
            .ThenBy(s => s.Name)
            .ToList();
    }

    public async Task<List<Item>> GetItemSuggestionsAsync(string? query = null)
    {
        var items = await _repository.GetAllItemsAsync();
        if (string.IsNullOrWhiteSpace(query))
            return items;

        var key = query.Trim().ToLowerInvariant();
        return items
            .Where(i => i.NormalizedName.Contains(key))
            .OrderByDescending(i => i.NormalizedName.StartsWith(key))
            .ThenBy(i => i.Name)
            .ToList();
    }

    public async Task<bool> DeletePriceAsync(int itemPriceId)
    {
        int deleted = await _repository.DeletePriceAsync(itemPriceId);
        if (deleted > 0)
        {
            PricesChanged?.Invoke(this, EventArgs.Empty);
            return true;
        }
        return false;
    }

    public static string NormalizeDisplayName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        return MultiSpaceRegex().Replace(raw.Trim(), " ");
    }

    public static string NormalizeKey(string? raw)
    {
        return NormalizeDisplayName(raw).ToLowerInvariant();
    }

    public static (decimal? Rate, string? UnitLabel, string? UnitGroup) NormalizeUnitPrice(
        decimal price,
        decimal quantity,
        string? unit)
    {
        if (price <= 0 || quantity <= 0)
            return (null, null, null);

        var normalized = ItemPriceUnits.NormalizeUnit(unit);
        return normalized switch
        {
            ItemPriceUnits.Gram => (decimal.Round(price / (quantity / 1000m), 2), "kg", "mass"),
            ItemPriceUnits.Kilogram => (decimal.Round(price / quantity, 2), "kg", "mass"),
            ItemPriceUnits.Milliliter => (decimal.Round(price / (quantity / 1000m), 2), "L", "volume"),
            ItemPriceUnits.Liter => (decimal.Round(price / quantity, 2), "L", "volume"),
            ItemPriceUnits.Dozen => (decimal.Round(price / (quantity * 12m), 2), "pc", "count"),
            ItemPriceUnits.Pieces => (decimal.Round(price / quantity, 2), "pc", "count"),
            _ => (null, null, null)
        };
    }

    private static ItemComparisonSummary BuildComparisonSummary(Item item, List<StorePriceQuote> quotes)
    {
        var summary = new ItemComparisonSummary
        {
            ItemId = item.Id,
            ItemName = item.Name,
            DefaultUnit = item.DefaultUnit,
            Category = item.Category
        };

        if (quotes.Count == 0)
            return summary;

        if (quotes.Count == 1)
        {
            var only = quotes[0];
            only.Rank = 1;
            only.IsBestDeal = false;
            summary.Quotes.Add(only);
            summary.BestQuote = only;
            summary.CanCompare = true;
            summary.BestDealLine = only.HasRate
                ? $"{only.StoreName} — {only.FormattedPrice} ({only.FormattedQuantity}) • {only.FormattedRate}"
                : $"{only.StoreName} — {only.FormattedPrice} ({only.FormattedQuantity})";
            return summary;
        }

        // Check if all quotes share a compatible normalized unit group (mass, volume, count)
        var groups = quotes
            .Select(q => NormalizeUnitPrice(q.Price, q.Quantity, q.Unit).UnitGroup)
            .ToList();
        bool allCompatibleNormalized = groups.All(g => g != null) && groups.Distinct().Count() == 1;

        // Check if all quotes share exact same unit + quantity (e.g., all "1 pack" or all "250 g")
        bool allExactSamePack = quotes
            .Select(q => (ItemPriceUnits.NormalizeUnit(q.Unit), q.Quantity))
            .Distinct()
            .Count() == 1;

        if (allExactSamePack)
        {
            var sorted = quotes
                .OrderBy(q => q.Price)
                .ThenByDescending(q => q.UpdatedAtUtc)
                .ToList();

            var best = sorted[0];
            var worst = sorted[^1];
            decimal savings = worst.Price - best.Price;

            for (int i = 0; i < sorted.Count; i++)
            {
                var q = sorted[i];
                q.Rank = i + 1;
                q.IsBestDeal = i == 0 && savings > 0;
                decimal delta = q.Price - best.Price;
                q.DeltaFromBest = delta;
                q.DeltaLabel = delta > 0 ? $"+{ItemPriceUnits.FormatRupees(delta)}" : (i == 0 && savings > 0 ? "BEST" : "SAME");
            }

            summary.CanCompare = true;
            summary.BestQuote = best;
            summary.SavingsAmount = savings;
            summary.SavingsBadgeText = savings > 0 ? $"Save {ItemPriceUnits.FormatRupees(savings)}" : "Same price";
            summary.BestDealLine = best.HasRate
                ? $"Best: {best.StoreName} — {best.FormattedPrice} ({best.FormattedQuantity}) • {best.FormattedRate}"
                : $"Best: {best.StoreName} — {best.FormattedPrice} ({best.FormattedQuantity})";
            summary.Quotes = sorted;
            return summary;
        }

        if (allCompatibleNormalized)
        {
            var sorted = quotes
                .OrderBy(q => q.NormalizedUnitPrice!.Value)
                .ThenByDescending(q => q.UpdatedAtUtc)
                .ToList();

            var best = sorted[0];
            var worst = sorted[^1];
            decimal rateDiff = worst.NormalizedUnitPrice!.Value - best.NormalizedUnitPrice!.Value;
            string rateUnit = best.NormalizedUnitLabel!;

            for (int i = 0; i < sorted.Count; i++)
            {
                var q = sorted[i];
                q.Rank = i + 1;
                q.IsRateComparison = true;
                q.IsBestDeal = i == 0 && rateDiff > 0;
                decimal delta = q.NormalizedUnitPrice!.Value - best.NormalizedUnitPrice!.Value;
                q.DeltaFromBest = delta;
                q.DeltaLabel = delta > 0
                    ? $"+{ItemPriceUnits.FormatRupees(delta)}/{rateUnit}"
                    : (i == 0 && rateDiff > 0 ? "BEST" : "SAME");
            }

            summary.CanCompare = true;
            summary.IsRateComparison = true;
            summary.BestQuote = best;
            summary.SavingsAmount = rateDiff;
            summary.SavingsBadgeText = rateDiff > 0
                ? $"Save {ItemPriceUnits.FormatRupees(rateDiff)}/{rateUnit}"
                : "Same rate";
            summary.BestDealLine = $"Best rate: {best.StoreName} — {best.FormattedRate} ({best.FormattedPrice} / {best.FormattedQuantity})";
            summary.Quotes = sorted;
            return summary;
        }

        // Mixed incompatible units (e.g., 250 g vs 1 pack)
        var unsorted = quotes
            .OrderByDescending(q => q.UpdatedAtUtc)
            .ToList();
        for (int i = 0; i < unsorted.Count; i++)
        {
            unsorted[i].Rank = i + 1;
        }

        summary.CanCompare = false;
        summary.IsMixedUnitWarning = true;
        summary.SavingsBadgeText = "Mixed units";
        summary.BestDealLine = "Different units recorded — cannot compare rates directly";
        summary.Quotes = unsorted;
        return summary;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiSpaceRegex();
}
