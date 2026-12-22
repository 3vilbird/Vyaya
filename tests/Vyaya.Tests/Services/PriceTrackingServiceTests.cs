using Vyaya.Data;
using Vyaya.Models;
using Vyaya.Services;
using Xunit;

namespace Vyaya.Tests.Services;

public class PriceTrackingServiceTests : IAsyncLifetime
{
    private readonly string _dbPath;
    private readonly AppDatabase _database;
    private readonly PriceTrackingRepository _repository;
    private readonly PriceTrackingService _service;

    public PriceTrackingServiceTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"vyaya_price_test_{Guid.NewGuid():N}.db3");
        _database = new AppDatabase(_dbPath);
        _repository = new PriceTrackingRepository(_database);
        _service = new PriceTrackingService(_repository);
    }

    public async Task InitializeAsync()
    {
        await _database.InitializeAsync();
    }

    public Task DisposeAsync()
    {
        try
        {
            if (File.Exists(_dbPath)) File.Delete(_dbPath);
            if (File.Exists(_dbPath + "-wal")) File.Delete(_dbPath + "-wal");
            if (File.Exists(_dbPath + "-shm")) File.Delete(_dbPath + "-shm");
        }
        catch { }
        return Task.CompletedTask;
    }

    [Fact]
    public async Task RecordPriceAsync_ComparesExactSamePack_AndHighlightsCheapestStore()
    {
        int changedCount = 0;
        _service.PricesChanged += (_, _) => changedCount++;

        var (first, updated1) = await _service.RecordPriceAsync("Reliance Smart Point", "Red Label Tea Powder", 250m, "g", 151m, "Groceries");
        var (second, updated2) = await _service.RecordPriceAsync("BigBasket", "Red Label Tea Powder", 250m, "g", 147m, "Groceries");

        Assert.False(updated1);
        Assert.False(updated2);
        Assert.Equal(2, changedCount);
        Assert.NotEqual(first.Id, second.Id);

        var overview = await _service.GetOverviewAsync();
        Assert.Equal(1, overview.TotalItems);
        Assert.Equal(2, overview.TotalStores);
        Assert.Equal(2, overview.TotalPriceRecords);
        Assert.Equal(1, overview.MultiStoreItems);
        Assert.Equal(4m, overview.TotalPotentialSavings);

        var tea = Assert.Single(overview.Items);
        Assert.True(tea.CanCompare);
        Assert.False(tea.IsRateComparison);
        Assert.Equal("BigBasket", tea.BestQuote!.StoreName);
        Assert.Equal(4m, tea.SavingsAmount);
        Assert.Equal("Save ₹4", tea.SavingsBadgeText);
        Assert.Equal("BigBasket", tea.Quotes[0].StoreName);
        Assert.True(tea.Quotes[0].IsBestDeal);
        Assert.Equal("BEST", tea.Quotes[0].DeltaLabel);
        Assert.Equal("Reliance Smart Point", tea.Quotes[1].StoreName);
        Assert.Equal("+₹4", tea.Quotes[1].DeltaLabel);
    }

    [Fact]
    public async Task RecordPriceAsync_UpsertsExistingItemAndStore_WithoutGrowingTable()
    {
        await _service.RecordPriceAsync("BigBasket", "Red Label Tea Powder", 250m, "grams", 147m);
        await _service.RecordPriceAsync("  bigbasket  ", "red label   tea powder", 250m, "g", 145m);

        var stores = await _repository.GetAllStoresAsync();
        var items = await _repository.GetAllItemsAsync();
        var prices = await _repository.GetAllPricesAsync();

        Assert.Single(stores);
        Assert.Single(items);
        Assert.Single(prices);
        Assert.Equal(145m, prices[0].Price);
        Assert.Equal(250m, prices[0].Quantity);
        Assert.Equal("g", prices[0].Unit);
    }

    [Fact]
    public async Task RecordPriceAsync_NormalizesCompatibleDifferentPackSizes()
    {
        // 250g @ ₹147 => ₹588/kg
        await _service.RecordPriceAsync("BigBasket", "Tea Powder", 250m, "g", 147m);
        // 1kg @ ₹570 => ₹570/kg (better rate!)
        await _service.RecordPriceAsync("DMart", "Tea Powder", 1m, "kg", 570m);

        var overview = await _service.GetOverviewAsync();
        var tea = Assert.Single(overview.Items);
        Assert.True(tea.CanCompare);
        Assert.True(tea.IsRateComparison);
        Assert.Equal("DMart", tea.BestQuote!.StoreName);
        Assert.Equal(570m, tea.BestQuote.NormalizedUnitPrice);
        Assert.Equal(18m, tea.SavingsAmount); // ₹588/kg - ₹570/kg = ₹18/kg
        Assert.Equal("Save ₹18/kg", tea.SavingsBadgeText);
        // Rate difference is not mixed into exact-pack TotalPotentialSavings
        Assert.Equal(0m, overview.TotalPotentialSavings);
    }

    [Fact]
    public async Task RecordPriceAsync_FlagsMixedIncompatibleUnits()
    {
        await _service.RecordPriceAsync("Store A", "Dishwash Bar", 250m, "g", 30m);
        await _service.RecordPriceAsync("Store B", "Dishwash Bar", 1m, "pack", 28m);

        var overview = await _service.GetOverviewAsync();
        var item = Assert.Single(overview.Items);
        Assert.False(item.CanCompare);
        Assert.True(item.IsMixedUnitWarning);
        Assert.Equal("Mixed units", item.SavingsBadgeText);
    }

    [Fact]
    public async Task RecordPricesBatchAsync_SavesMultipleItems_AndSupportsSearchAndDelete()
    {
        var drafts = new List<ItemPriceEntryDraft>
        {
            new() { ItemName = "Sugar", Quantity = 1m, Unit = "kg", Price = 46m },
            new() { ItemName = "Toor Dal", Quantity = 500m, Unit = "g", Price = 88m }
        };

        var expenseId = Guid.NewGuid();
        var (inserted, updated) = await _service.RecordPricesBatchAsync("DMart", drafts, "Groceries", expenseId);
        Assert.Equal(2, inserted);
        Assert.Equal(0, updated);

        // Update one, keep one new
        drafts[0].Price = 44m;
        drafts.Add(new ItemPriceEntryDraft { ItemName = "Milk", Quantity = 500m, Unit = "ml", Price = 29m });
        var (inserted2, updated2) = await _service.RecordPricesBatchAsync("DMart", drafts, "Groceries", expenseId);
        Assert.Equal(1, inserted2);
        Assert.Equal(2, updated2);

        // Search
        var filtered = await _service.GetOverviewAsync(searchQuery: "dal");
        Assert.Single(filtered.Items);
        Assert.Equal("Toor Dal", filtered.Items[0].ItemName);

        // Delete
        var priceId = filtered.Items[0].Quotes[0].ItemPriceId;
        Assert.True(await _service.DeletePriceAsync(priceId));
        var afterDelete = await _service.GetOverviewAsync(searchQuery: "dal");
        Assert.Empty(afterDelete.Items);
    }

    [Fact]
    public void NormalizeUnitPrice_HandlesWeightVolumeAndCount()
    {
        var (gRate, gLabel, gGroup) = PriceTrackingService.NormalizeUnitPrice(147m, 250m, "g");
        Assert.Equal(588m, gRate);
        Assert.Equal("kg", gLabel);
        Assert.Equal("mass", gGroup);

        var (mlRate, mlLabel, mlGroup) = PriceTrackingService.NormalizeUnitPrice(60m, 500m, "ml");
        Assert.Equal(120m, mlRate);
        Assert.Equal("L", mlLabel);
        Assert.Equal("volume", mlGroup);

        var (dzRate, dzLabel, dzGroup) = PriceTrackingService.NormalizeUnitPrice(84m, 1m, "dozen");
        Assert.Equal(7m, dzRate);
        Assert.Equal("pc", dzLabel);
        Assert.Equal("count", dzGroup);

        var (pkRate, _, _) = PriceTrackingService.NormalizeUnitPrice(50m, 1m, "pack");
        Assert.Null(pkRate);
    }

    [Fact]
    public async Task ItemPriceEntryViewModel_SyncsStoreName_CommitsPendingDraft_AndUpserts()
    {
        decimal appliedTotal = 0m;
        var entryVm = new Vyaya.ViewModels.ItemPriceEntryViewModel(
            _service,
            showUseTotalButton: true,
            onApplyTotal: t => appliedTotal = t);

        entryVm.Reset("Reliance Smart Point");
        Assert.Equal("Reliance Smart Point", entryVm.StoreName);

        // Editing merchant name before manual override keeps store synced
        entryVm.SyncSuggestedStoreName("Reliance Smart");
        Assert.Equal("Reliance Smart", entryVm.StoreName);

        // Manually override store name -> merchant sync should not clobber it
        entryVm.StoreName = "BigBasket";
        entryVm.SyncSuggestedStoreName("Other Merchant");
        Assert.Equal("BigBasket", entryVm.StoreName);

        // Typing an item without tapping "+ Add" still commits cleanly on save
        entryVm.DraftItemName = "Red Label Tea Powder";
        entryVm.DraftQuantityText = "250";
        entryVm.DraftSelectedUnit = "g";
        entryVm.DraftPriceText = "147";
        Assert.True(entryVm.TryCommitPendingDraft(out var err));
        Assert.Null(err);
        Assert.Single(entryVm.StagedItems);

        entryVm.ApplyTotalCommand.Execute(null);
        Assert.Equal(147m, appliedTotal);

        var (inserted, updated) = await entryVm.SaveAllAsync("Fallback", "Groceries", Guid.NewGuid());
        Assert.Equal(1, inserted);
        Assert.Equal(0, updated);

        var overview = await _service.GetOverviewAsync();
        var item = Assert.Single(overview.Items);
        Assert.Equal("Red Label Tea Powder", item.ItemName);
        Assert.Equal("BigBasket", item.Quotes[0].StoreName);
        Assert.Equal(147m, item.Quotes[0].Price);
    }
}
