using Vyaya.Models;

namespace Vyaya.Data;

public interface IPriceTrackingRepository
{
    Task<List<Store>> GetAllStoresAsync();
    Task<Store?> GetStoreByNormalizedNameAsync(string normalizedName);
    Task<Store> GetOrCreateStoreAsync(string displayName, string normalizedName);

    Task<List<Item>> GetAllItemsAsync();
    Task<Item?> GetItemByNormalizedNameAsync(string normalizedName);
    Task<Item> GetOrCreateItemAsync(string displayName, string normalizedName, string defaultUnit, string? category);

    Task<List<ItemPrice>> GetAllPricesAsync();
    Task<ItemPrice?> GetPriceByIdAsync(int id);
    Task<ItemPrice?> GetPriceAsync(int itemId, int storeId);
    Task<(ItemPrice Price, bool WasUpdated)> UpsertPriceAsync(
        int itemId,
        int storeId,
        decimal quantity,
        string unit,
        decimal price,
        Guid? sourceExpenseId = null);
    Task<int> DeletePriceAsync(int id);
}
