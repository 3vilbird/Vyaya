using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Vyaya.Models;
using Vyaya.Services;

namespace Vyaya.ViewModels;

public partial class ItemPriceEntryViewModel : ObservableObject
{
    private readonly IPriceTrackingService _priceTrackingService;
    private readonly Action<decimal>? _onApplyTotal;
    private bool _isSettingSuggestedStore;
    private bool _storeManuallyEdited;
    private List<Store> _allStores = new();
    private List<Item> _allItems = new();

    [ObservableProperty]
    private bool _isExpanded;

    [ObservableProperty]
    private string _storeName = string.Empty;

    [ObservableProperty]
    private string _draftItemName = string.Empty;

    [ObservableProperty]
    private string _draftQuantityText = string.Empty;

    [ObservableProperty]
    private string _draftSelectedUnit = ItemPriceUnits.Gram;

    [ObservableProperty]
    private string _draftPriceText = string.Empty;

    [ObservableProperty]
    private string _validationError = string.Empty;

    [ObservableProperty]
    private bool _hasValidationError;

    [ObservableProperty]
    private bool _showUseTotalButton;

    [ObservableProperty]
    private bool _hasStagedItems;

    [ObservableProperty]
    private decimal _stagedTotalAmount;

    [ObservableProperty]
    private string _stagedTotalFormatted = "₹0";

    [ObservableProperty]
    private string _headerBadgeText = "Optional";

    [ObservableProperty]
    private string _chevronText = "▾";

    [ObservableProperty]
    private bool _hasStoreSuggestions;

    [ObservableProperty]
    private bool _hasItemSuggestions;

    public IReadOnlyList<string> AvailableUnits => ItemPriceUnits.All;
    public ObservableCollection<ItemPriceEntryDraft> StagedItems { get; } = new();
    public ObservableCollection<string> StoreSuggestions { get; } = new();
    public ObservableCollection<string> ItemSuggestions { get; } = new();

    public ItemPriceEntryViewModel(
        IPriceTrackingService priceTrackingService,
        bool showUseTotalButton = false,
        Action<decimal>? onApplyTotal = null)
    {
        _priceTrackingService = priceTrackingService;
        _showUseTotalButton = showUseTotalButton;
        _onApplyTotal = onApplyTotal;
    }

    partial void OnIsExpandedChanged(bool value)
    {
        ChevronText = value ? "▴" : "▾";
        if (value)
        {
            _ = LoadSuggestionsAsync();
        }
    }

    partial void OnStoreNameChanged(string value)
    {
        if (!_isSettingSuggestedStore)
        {
            _storeManuallyEdited = true;
        }
        RefreshStoreSuggestions();
    }

    partial void OnDraftItemNameChanged(string value)
    {
        RefreshItemSuggestions();
    }

    public void SyncSuggestedStoreName(string? merchantName)
    {
        if (_storeManuallyEdited)
            return;

        _isSettingSuggestedStore = true;
        try
        {
            StoreName = merchantName?.Trim() ?? string.Empty;
        }
        finally
        {
            _isSettingSuggestedStore = false;
        }
    }

    public void Reset(string? initialStoreName = null)
    {
        StagedItems.Clear();
        DraftItemName = string.Empty;
        DraftQuantityText = string.Empty;
        DraftSelectedUnit = ItemPriceUnits.Gram;
        DraftPriceText = string.Empty;
        ClearValidationError();
        IsExpanded = false;
        _storeManuallyEdited = false;

        _isSettingSuggestedStore = true;
        try
        {
            StoreName = initialStoreName?.Trim() ?? string.Empty;
        }
        finally
        {
            _isSettingSuggestedStore = false;
        }

        UpdateTotals();
    }

    public async Task LoadSuggestionsAsync()
    {
        try
        {
            _allStores = await _priceTrackingService.GetStoreSuggestionsAsync();
            _allItems = await _priceTrackingService.GetItemSuggestionsAsync();
            RefreshStoreSuggestions();
            RefreshItemSuggestions();
        }
        catch { }
    }

    [RelayCommand]
    public void ToggleExpanded()
    {
        IsExpanded = !IsExpanded;
    }

    [RelayCommand]
    public void SelectStoreSuggestion(string? store)
    {
        if (string.IsNullOrWhiteSpace(store))
            return;

        StoreName = store;
        HasStoreSuggestions = false;
    }

    [RelayCommand]
    public void SelectItemSuggestion(string? itemName)
    {
        if (string.IsNullOrWhiteSpace(itemName))
            return;

        DraftItemName = itemName;
        var match = _allItems.FirstOrDefault(i =>
            string.Equals(i.Name, itemName, StringComparison.OrdinalIgnoreCase));
        if (match != null && !string.IsNullOrWhiteSpace(match.DefaultUnit))
        {
            DraftSelectedUnit = match.DefaultUnit;
        }
        HasItemSuggestions = false;
    }

    [RelayCommand]
    public void SelectUnit(string? unit)
    {
        if (!string.IsNullOrWhiteSpace(unit))
        {
            DraftSelectedUnit = ItemPriceUnits.NormalizeUnit(unit);
        }
    }

    [RelayCommand]
    public void AddItem()
    {
        ClearValidationError();

        var itemName = PriceTrackingService.NormalizeDisplayName(DraftItemName);
        if (string.IsNullOrWhiteSpace(itemName))
        {
            SetValidationError("Enter an item name (e.g., Red Label Tea Powder).");
            return;
        }

        if (!TryParsePositiveDecimal(DraftQuantityText, out var quantity))
        {
            SetValidationError("Enter a valid quantity greater than 0.");
            return;
        }

        if (!TryParsePositiveDecimal(DraftPriceText, out var price))
        {
            SetValidationError("Enter a valid item price greater than 0.");
            return;
        }

        var unit = ItemPriceUnits.NormalizeUnit(DraftSelectedUnit);

        // Replace in-flight duplicate item name if user adds same item twice in one bill
        var existing = StagedItems.FirstOrDefault(i =>
            string.Equals(PriceTrackingService.NormalizeKey(i.ItemName), PriceTrackingService.NormalizeKey(itemName), StringComparison.Ordinal));
        if (existing != null)
        {
            StagedItems.Remove(existing);
        }

        StagedItems.Add(new ItemPriceEntryDraft
        {
            ItemName = itemName,
            Quantity = quantity,
            Unit = unit,
            Price = price
        });

        DraftItemName = string.Empty;
        DraftQuantityText = string.Empty;
        DraftPriceText = string.Empty;
        HasItemSuggestions = false;
        UpdateTotals();
    }

    [RelayCommand]
    public void RemoveItem(ItemPriceEntryDraft? draft)
    {
        if (draft == null)
            return;

        StagedItems.Remove(draft);
        UpdateTotals();
    }

    [RelayCommand]
    public void ApplyTotal()
    {
        if (StagedTotalAmount > 0)
        {
            _onApplyTotal?.Invoke(StagedTotalAmount);
        }
    }

    /// <summary>
    /// If the user typed item name/qty/price and forgot to press "+ Add Item" before saving,
    /// validate and stage it automatically. Returns false if partially filled and invalid.
    /// </summary>
    public bool TryCommitPendingDraft(out string? error)
    {
        error = null;
        bool anyInput = !string.IsNullOrWhiteSpace(DraftItemName) ||
                        !string.IsNullOrWhiteSpace(DraftQuantityText) ||
                        !string.IsNullOrWhiteSpace(DraftPriceText);

        if (!anyInput)
            return true;

        AddItem();
        if (HasValidationError)
        {
            IsExpanded = true;
            error = ValidationError;
            return false;
        }
        return true;
    }

    public async Task<(int Inserted, int Updated)> SaveAllAsync(
        string? fallbackStoreName,
        string? defaultCategory,
        Guid? sourceExpenseId)
    {
        if (StagedItems.Count == 0)
            return (0, 0);

        var targetStore = !string.IsNullOrWhiteSpace(StoreName)
            ? StoreName
            : fallbackStoreName ?? string.Empty;

        if (string.IsNullOrWhiteSpace(targetStore))
            throw new InvalidOperationException("Enter a Store Name to save tracked item prices.");

        return await _priceTrackingService.RecordPricesBatchAsync(
            targetStore,
            StagedItems.ToList(),
            defaultCategory,
            sourceExpenseId);
    }

    private void RefreshStoreSuggestions()
    {
        StoreSuggestions.Clear();
        var key = StoreName?.Trim().ToLowerInvariant() ?? string.Empty;

        var matches = string.IsNullOrEmpty(key)
            ? _allStores.Take(5)
            : _allStores
                .Where(s => s.NormalizedName.Contains(key) && !string.Equals(s.NormalizedName, key, StringComparison.Ordinal))
                .OrderByDescending(s => s.NormalizedName.StartsWith(key))
                .Take(5);

        foreach (var store in matches)
        {
            StoreSuggestions.Add(store.Name);
        }

        HasStoreSuggestions = StoreSuggestions.Count > 0;
    }

    private void RefreshItemSuggestions()
    {
        ItemSuggestions.Clear();
        var key = DraftItemName?.Trim().ToLowerInvariant() ?? string.Empty;

        var matches = string.IsNullOrEmpty(key)
            ? _allItems.Take(5)
            : _allItems
                .Where(i => i.NormalizedName.Contains(key) && !string.Equals(i.NormalizedName, key, StringComparison.Ordinal))
                .OrderByDescending(i => i.NormalizedName.StartsWith(key))
                .Take(5);

        foreach (var item in matches)
        {
            ItemSuggestions.Add(item.Name);
        }

        HasItemSuggestions = ItemSuggestions.Count > 0;
    }

    private void UpdateTotals()
    {
        HasStagedItems = StagedItems.Count > 0;
        StagedTotalAmount = StagedItems.Sum(i => i.Price);
        StagedTotalFormatted = ItemPriceUnits.FormatRupees(StagedTotalAmount);
        HeaderBadgeText = StagedItems.Count switch
        {
            0 => "Optional",
            1 => "1 item",
            _ => $"{StagedItems.Count} items"
        };
    }

    private void SetValidationError(string message)
    {
        ValidationError = message;
        HasValidationError = true;
    }

    private void ClearValidationError()
    {
        ValidationError = string.Empty;
        HasValidationError = false;
    }

    private static bool TryParsePositiveDecimal(string? raw, out decimal value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var cleaned = raw.Replace(",", "").Replace("₹", "").Trim();
        return decimal.TryParse(cleaned, NumberStyles.Number | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value) && value > 0;
    }
}
