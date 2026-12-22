using Vyaya.Models;

namespace Vyaya.Services;

public interface IPriceTrackingService
{
    event EventHandler? PricesChanged;

    Task<(ItemPrice Record, bool WasUpdated)> RecordPriceAsync(
        string storeName,
        string itemName,
        decimal quantity,
        string unit,
        decimal price,
        string? category = null,
        Guid? sourceExpenseId = null);

    Task<(int InsertedCount, int UpdatedCount)> RecordPricesBatchAsync(
        string storeName,
        IEnumerable<ItemPriceEntryDraft> entries,
        string? defaultCategory = null,
        Guid? sourceExpenseId = null);

    Task<PriceTrackerOverview> GetOverviewAsync(string? searchQuery = null, string? storeFilter = null);
    Task<List<Store>> GetStoreSuggestionsAsync(string? query = null);
    Task<List<Item>> GetItemSuggestionsAsync(string? query = null);
    Task<bool> DeletePriceAsync(int itemPriceId);
}
