using Vyaya.Models;

namespace Vyaya.Data;

public class PriceTrackingRepository : IPriceTrackingRepository
{
    private readonly AppDatabase _database;

    public PriceTrackingRepository(AppDatabase database)
    {
        _database = database;
    }

    public async Task<List<Store>> GetAllStoresAsync()
    {
        await _database.InitializeAsync();
        return await _database.Connection.Table<Store>()
            .OrderBy(s => s.Name)
            .ToListAsync();
    }

    public async Task<Store?> GetStoreByNormalizedNameAsync(string normalizedName)
    {
        await _database.InitializeAsync();
        return await _database.Connection.Table<Store>()
            .FirstOrDefaultAsync(s => s.NormalizedName == normalizedName);
    }

    public async Task<Store> GetOrCreateStoreAsync(string displayName, string normalizedName)
    {
        await _database.InitializeAsync();
        await _database.WriteLock.WaitAsync();
        try
        {
            var existing = await _database.Connection.Table<Store>()
                .FirstOrDefaultAsync(s => s.NormalizedName == normalizedName);

            if (existing != null)
            {
                if (!string.Equals(existing.Name, displayName, StringComparison.Ordinal))
                {
                    existing.Name = displayName;
                    existing.UpdatedAtUtc = DateTime.UtcNow;
                    await _database.Connection.UpdateAsync(existing);
                }
                return existing;
            }

            var now = DateTime.UtcNow;
            var store = new Store
            {
                Name = displayName,
                NormalizedName = normalizedName,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            };
            await _database.Connection.InsertAsync(store);
            return store;
        }
        finally
        {
            _database.WriteLock.Release();
        }
    }

    public async Task<List<Item>> GetAllItemsAsync()
    {
        await _database.InitializeAsync();
        return await _database.Connection.Table<Item>()
            .OrderBy(i => i.Name)
            .ToListAsync();
    }

    public async Task<Item?> GetItemByNormalizedNameAsync(string normalizedName)
    {
        await _database.InitializeAsync();
        return await _database.Connection.Table<Item>()
            .FirstOrDefaultAsync(i => i.NormalizedName == normalizedName);
    }

    public async Task<Item> GetOrCreateItemAsync(string displayName, string normalizedName, string defaultUnit, string? category)
    {
        await _database.InitializeAsync();
        await _database.WriteLock.WaitAsync();
        try
        {
            var existing = await _database.Connection.Table<Item>()
                .FirstOrDefaultAsync(i => i.NormalizedName == normalizedName);

            if (existing != null)
            {
                bool changed = false;
                if (!string.IsNullOrWhiteSpace(defaultUnit) && !string.Equals(existing.DefaultUnit, defaultUnit, StringComparison.Ordinal))
                {
                    existing.DefaultUnit = defaultUnit;
                    changed = true;
                }
                if (!string.IsNullOrWhiteSpace(category) && string.IsNullOrWhiteSpace(existing.Category))
                {
                    existing.Category = category;
                    changed = true;
                }
                if (changed)
                {
                    existing.UpdatedAtUtc = DateTime.UtcNow;
                    await _database.Connection.UpdateAsync(existing);
                }
                return existing;
            }

            var now = DateTime.UtcNow;
            var item = new Item
            {
                Name = displayName,
                NormalizedName = normalizedName,
                DefaultUnit = defaultUnit,
                Category = category,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            };
            await _database.Connection.InsertAsync(item);
            return item;
        }
        finally
        {
            _database.WriteLock.Release();
        }
    }

    public async Task<List<ItemPrice>> GetAllPricesAsync()
    {
        await _database.InitializeAsync();
        return await _database.Connection.Table<ItemPrice>()
            .OrderByDescending(p => p.UpdatedAtUtc)
            .ToListAsync();
    }

    public async Task<ItemPrice?> GetPriceByIdAsync(int id)
    {
        await _database.InitializeAsync();
        return await _database.Connection.Table<ItemPrice>()
            .FirstOrDefaultAsync(p => p.Id == id);
    }

    public async Task<ItemPrice?> GetPriceAsync(int itemId, int storeId)
    {
        await _database.InitializeAsync();
        return await _database.Connection.Table<ItemPrice>()
            .FirstOrDefaultAsync(p => p.ItemId == itemId && p.StoreId == storeId);
    }

    public async Task<(ItemPrice Price, bool WasUpdated)> UpsertPriceAsync(
        int itemId,
        int storeId,
        decimal quantity,
        string unit,
        decimal price,
        Guid? sourceExpenseId = null)
    {
        await _database.InitializeAsync();
        await _database.WriteLock.WaitAsync();
        try
        {
            var existing = await _database.Connection.Table<ItemPrice>()
                .FirstOrDefaultAsync(p => p.ItemId == itemId && p.StoreId == storeId);

            var now = DateTime.UtcNow;
            if (existing != null)
            {
                existing.Quantity = quantity;
                existing.Unit = unit;
                existing.Price = price;
                existing.LastSourceExpenseId = sourceExpenseId ?? existing.LastSourceExpenseId;
                existing.UpdatedAtUtc = now;
                await _database.Connection.UpdateAsync(existing);
                return (existing, true);
            }

            var created = new ItemPrice
            {
                ItemId = itemId,
                StoreId = storeId,
                Quantity = quantity,
                Unit = unit,
                Price = price,
                LastSourceExpenseId = sourceExpenseId,
                UpdatedAtUtc = now
            };
            await _database.Connection.InsertAsync(created);
            return (created, false);
        }
        finally
        {
            _database.WriteLock.Release();
        }
    }

    public async Task<int> DeletePriceAsync(int id)
    {
        await _database.InitializeAsync();
        await _database.WriteLock.WaitAsync();
        try
        {
            return await _database.Connection.DeleteAsync<ItemPrice>(id);
        }
        finally
        {
            _database.WriteLock.Release();
        }
    }
}
