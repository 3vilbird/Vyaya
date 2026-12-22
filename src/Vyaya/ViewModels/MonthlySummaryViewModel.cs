using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Vyaya.Controls;
using Vyaya.Models;
using Vyaya.Services;

namespace Vyaya.ViewModels;

public class ChartBasisOptionItem
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Subtitle { get; set; } = string.Empty;
    public string Icon { get; set; } = string.Empty;
    public bool IsSelected { get; set; }
}

public partial class MonthlySummaryViewModel : BaseViewModel
{
    private readonly IExpenseReportService _reportService;
    private readonly IExpenseService _expenseService;
    private readonly IExportService _exportService;
    private readonly IPriceTrackingService _priceTrackingService;
    private readonly SmsPendingBadgeWatcher _smsBadgeWatcher;

    private MonthlyExpenseSummary? _currentSummary;
    private List<Expense> _currentExpenses = new();
    private List<Store> _allStoresForModal = new();
    private List<Item> _allItemsForModal = new();

    [ObservableProperty]
    private int _pendingSmsCount;

    [ObservableProperty]
    private int _selectedYear;

    [ObservableProperty]
    private int _selectedMonth;

    [ObservableProperty]
    private string _monthDisplayTitle = string.Empty;

    [ObservableProperty]
    private string _totalSpendingFormatted = "₹0";

    [ObservableProperty]
    private decimal _totalSpendingRaw;

    [ObservableProperty]
    private int _totalTransactions;

    [ObservableProperty]
    private string _averageExpenseFormatted = "₹0";

    [ObservableProperty]
    private bool _hasNoData;

    [ObservableProperty]
    private string _selectedChartBasis = "Category";

    [ObservableProperty]
    private bool _isBasisModalOpen;

    [ObservableProperty]
    private DonutChartDrawable _chartDrawable = new();

    // Segmented Tab: Spending vs Price Tracker
    [ObservableProperty]
    private bool _isSpendingTabSelected = true;

    [ObservableProperty]
    private bool _isPriceTrackerTabSelected;

    // Price Tracker Dashboard State
    [ObservableProperty]
    private string _priceSearchQuery = string.Empty;

    [ObservableProperty]
    private string _selectedStoreFilter = "All";

    [ObservableProperty]
    private int _trackedItemsCount;

    [ObservableProperty]
    private int _trackedStoresCount;

    [ObservableProperty]
    private string _potentialSavingsFormatted = "₹0";

    [ObservableProperty]
    private bool _hasNoTrackedPrices = true;

    [ObservableProperty]
    private bool _isPriceModalOpen;

    [ObservableProperty]
    private string _priceModalTitle = "Add / Update Item Price";

    [ObservableProperty]
    private string _priceModalItemName = string.Empty;

    [ObservableProperty]
    private string _priceModalStoreName = string.Empty;

    [ObservableProperty]
    private string _priceModalQuantityText = string.Empty;

    [ObservableProperty]
    private string _priceModalUnit = ItemPriceUnits.Gram;

    [ObservableProperty]
    private string _priceModalPriceText = string.Empty;

    [ObservableProperty]
    private string _priceModalError = string.Empty;

    [ObservableProperty]
    private bool _hasPriceModalError;

    [ObservableProperty]
    private bool _hasModalStoreSuggestions;

    [ObservableProperty]
    private bool _hasModalItemSuggestions;

    public IReadOnlyList<string> AvailableUnits => ItemPriceUnits.All;
    public ObservableCollection<ChartBasisOptionItem> BasisOptions { get; } = new();
    public ObservableCollection<ChartSegment> CurrentChartSegments { get; } = new();
    public ObservableCollection<CategoryExpenseSummary> CategoryBreakdown { get; } = new();
    public ObservableCollection<PaymentMethodExpenseSummary> PaymentMethodBreakdown { get; } = new();
    public ObservableCollection<ItemComparisonSummary> PriceComparisons { get; } = new();
    public ObservableCollection<string> StoreFilters { get; } = new() { "All" };
    public ObservableCollection<string> ModalStoreSuggestions { get; } = new();
    public ObservableCollection<string> ModalItemSuggestions { get; } = new();

    public MonthlySummaryViewModel(
        IExpenseReportService reportService,
        IExpenseService expenseService,
        IExportService exportService,
        ISmsReaderService smsReaderService,
        IPriceTrackingService priceTrackingService)
    {
        _reportService = reportService;
        _expenseService = expenseService;
        _exportService = exportService;
        _priceTrackingService = priceTrackingService;
        _smsBadgeWatcher = new SmsPendingBadgeWatcher(smsReaderService, count => PendingSmsCount = count);
        _priceTrackingService.PricesChanged += OnPricesChanged;
        Title = "Analytics";

        var now = DateTime.Now;
        SelectedYear = now.Year;
        SelectedMonth = now.Month;

        RefreshBasisOptions();
    }

    partial void OnPriceSearchQueryChanged(string value)
    {
        _ = LoadPriceTrackerAsync();
    }

    partial void OnPriceModalStoreNameChanged(string value)
    {
        RefreshModalStoreSuggestions();
    }

    partial void OnPriceModalItemNameChanged(string value)
    {
        RefreshModalItemSuggestions();
    }

    [RelayCommand]
    public async Task SelectTabAsync(string tab)
    {
        bool showPrices = string.Equals(tab, "Prices", StringComparison.OrdinalIgnoreCase);
        IsPriceTrackerTabSelected = showPrices;
        IsSpendingTabSelected = !showPrices;

        if (showPrices)
        {
            await LoadPriceTrackerAsync();
        }
    }

    [RelayCommand]
    public async Task SelectStoreFilterAsync(string? storeName)
    {
        SelectedStoreFilter = string.IsNullOrWhiteSpace(storeName) ? "All" : storeName;
        await LoadPriceTrackerAsync();
    }

    [RelayCommand]
    public async Task LoadPriceTrackerAsync()
    {
        try
        {
            var overview = await _priceTrackingService.GetOverviewAsync(PriceSearchQuery, SelectedStoreFilter);
            TrackedItemsCount = overview.TotalItems;
            TrackedStoresCount = overview.TotalStores;
            PotentialSavingsFormatted = overview.FormattedTotalSavings;
            HasNoTrackedPrices = overview.Items.Count == 0;

            PriceComparisons.Clear();
            foreach (var item in overview.Items)
            {
                PriceComparisons.Add(item);
            }

            // Refresh store filter pills
            var desiredStores = new List<string> { "All" };
            desiredStores.AddRange(overview.StoreNames);
            if (!StoreFilters.SequenceEqual(desiredStores))
            {
                StoreFilters.Clear();
                foreach (var s in desiredStores)
                {
                    StoreFilters.Add(s);
                }
            }
        }
        catch (Exception ex)
        {
            SetError($"Error loading prices: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task OpenAddPriceModalAsync()
    {
        PriceModalTitle = "Add / Update Item Price";
        PriceModalItemName = string.Empty;
        PriceModalStoreName = string.Empty;
        PriceModalQuantityText = string.Empty;
        PriceModalUnit = ItemPriceUnits.Gram;
        PriceModalPriceText = string.Empty;
        PriceModalError = string.Empty;
        HasPriceModalError = false;
        await LoadModalSuggestionsAsync();
        IsPriceModalOpen = true;
    }

    [RelayCommand]
    public async Task OpenEditPriceModalAsync(StorePriceQuote? quote)
    {
        if (quote == null)
            return;

        PriceModalTitle = "Update Store Price";
        PriceModalItemName = quote.ItemName;
        PriceModalStoreName = quote.StoreName;
        PriceModalQuantityText = quote.Quantity.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        PriceModalUnit = quote.Unit;
        PriceModalPriceText = quote.Price.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        PriceModalError = string.Empty;
        HasPriceModalError = false;
        await LoadModalSuggestionsAsync();
        IsPriceModalOpen = true;
    }

    [RelayCommand]
    public void ClosePriceModal()
    {
        IsPriceModalOpen = false;
    }

    [RelayCommand]
    public void SelectPriceModalUnit(string? unit)
    {
        if (!string.IsNullOrWhiteSpace(unit))
        {
            PriceModalUnit = ItemPriceUnits.NormalizeUnit(unit);
        }
    }

    [RelayCommand]
    public void SelectModalStoreSuggestion(string? store)
    {
        if (!string.IsNullOrWhiteSpace(store))
        {
            PriceModalStoreName = store;
            HasModalStoreSuggestions = false;
        }
    }

    [RelayCommand]
    public void SelectModalItemSuggestion(string? item)
    {
        if (!string.IsNullOrWhiteSpace(item))
        {
            PriceModalItemName = item;
            var match = _allItemsForModal.FirstOrDefault(i =>
                string.Equals(i.Name, item, StringComparison.OrdinalIgnoreCase));
            if (match != null && !string.IsNullOrWhiteSpace(match.DefaultUnit))
            {
                PriceModalUnit = match.DefaultUnit;
            }
            HasModalItemSuggestions = false;
        }
    }

    [RelayCommand]
    public async Task SavePriceModalAsync()
    {
        PriceModalError = string.Empty;
        HasPriceModalError = false;

        var itemName = PriceTrackingService.NormalizeDisplayName(PriceModalItemName);
        var storeName = PriceTrackingService.NormalizeDisplayName(PriceModalStoreName);

        if (string.IsNullOrWhiteSpace(itemName))
        {
            PriceModalError = "Enter an item name.";
            HasPriceModalError = true;
            return;
        }
        if (string.IsNullOrWhiteSpace(storeName))
        {
            PriceModalError = "Enter a store name.";
            HasPriceModalError = true;
            return;
        }
        if (!decimal.TryParse(PriceModalQuantityText.Replace(",", "").Trim(), System.Globalization.NumberStyles.Number | System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var qty) || qty <= 0)
        {
            PriceModalError = "Enter a valid quantity greater than 0.";
            HasPriceModalError = true;
            return;
        }
        if (!decimal.TryParse(PriceModalPriceText.Replace(",", "").Replace("₹", "").Trim(), System.Globalization.NumberStyles.Number | System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var price) || price <= 0)
        {
            PriceModalError = "Enter a valid price greater than 0.";
            HasPriceModalError = true;
            return;
        }

        try
        {
            await _priceTrackingService.RecordPriceAsync(storeName, itemName, qty, PriceModalUnit, price);
            IsPriceModalOpen = false;
            await LoadPriceTrackerAsync();
        }
        catch (Exception ex)
        {
            PriceModalError = ex.Message;
            HasPriceModalError = true;
        }
    }

    [RelayCommand]
    public async Task DeletePriceQuoteAsync(StorePriceQuote? quote)
    {
        if (quote == null)
            return;

        bool confirmed = true;
        if (Shell.Current != null)
        {
            confirmed = await Shell.Current.DisplayAlertAsync(
                "Remove Store Price",
                $"Remove {quote.ItemName} ({quote.FormattedPrice}) at {quote.StoreName}?",
                "Remove",
                "Cancel");
        }

        if (!confirmed)
            return;

        await _priceTrackingService.DeletePriceAsync(quote.ItemPriceId);
        await LoadPriceTrackerAsync();
    }

    private async Task LoadModalSuggestionsAsync()
    {
        _allStoresForModal = await _priceTrackingService.GetStoreSuggestionsAsync();
        _allItemsForModal = await _priceTrackingService.GetItemSuggestionsAsync();
        RefreshModalStoreSuggestions();
        RefreshModalItemSuggestions();
    }

    private void RefreshModalStoreSuggestions()
    {
        ModalStoreSuggestions.Clear();
        var key = PriceModalStoreName?.Trim().ToLowerInvariant() ?? string.Empty;
        var matches = string.IsNullOrEmpty(key)
            ? _allStoresForModal.Take(5)
            : _allStoresForModal
                .Where(s => s.NormalizedName.Contains(key) && !string.Equals(s.NormalizedName, key, StringComparison.Ordinal))
                .Take(5);
        foreach (var s in matches)
            ModalStoreSuggestions.Add(s.Name);
        HasModalStoreSuggestions = ModalStoreSuggestions.Count > 0;
    }

    private void RefreshModalItemSuggestions()
    {
        ModalItemSuggestions.Clear();
        var key = PriceModalItemName?.Trim().ToLowerInvariant() ?? string.Empty;
        var matches = string.IsNullOrEmpty(key)
            ? _allItemsForModal.Take(5)
            : _allItemsForModal
                .Where(i => i.NormalizedName.Contains(key) && !string.Equals(i.NormalizedName, key, StringComparison.Ordinal))
                .Take(5);
        foreach (var i in matches)
            ModalItemSuggestions.Add(i.Name);
        HasModalItemSuggestions = ModalItemSuggestions.Count > 0;
    }

    private void OnPricesChanged(object? sender, EventArgs e)
    {
        try
        {
            if (MainThread.IsMainThread)
                _ = LoadPriceTrackerAsync();
            else
                MainThread.BeginInvokeOnMainThread(() => _ = LoadPriceTrackerAsync());
        }
        catch
        {
            _ = LoadPriceTrackerAsync();
        }
    }

    partial void OnSelectedChartBasisChanged(string value)
    {
        RefreshBasisOptions();
        RefreshChart();
    }

    private void RefreshBasisOptions()
    {
        BasisOptions.Clear();
        BasisOptions.Add(new ChartBasisOptionItem
        {
            Id = "Category",
            Title = "By Category",
            Subtitle = "Food, Groceries, Travel, Shopping, Bills...",
            Icon = "🍔",
            IsSelected = SelectedChartBasis == "Category"
        });

        BasisOptions.Add(new ChartBasisOptionItem
        {
            Id = "Payment Method",
            Title = "By Payment Method",
            Subtitle = "UPI, Cash, Credit Card, Debit Card, Bank Transfer",
            Icon = "💳",
            IsSelected = SelectedChartBasis == "Payment Method"
        });

        BasisOptions.Add(new ChartBasisOptionItem
        {
            Id = "Entry Type",
            Title = "By Entry Mode",
            Subtitle = "Scan & Pay QR vs Add Manually",
            Icon = "⚡",
            IsSelected = SelectedChartBasis == "Entry Type"
        });
    }

    [RelayCommand]
    public void OpenBasisModal()
    {
        RefreshBasisOptions();
        IsBasisModalOpen = true;
    }

    [RelayCommand]
    public void CloseBasisModal()
    {
        IsBasisModalOpen = false;
    }

    [RelayCommand]
    public void SelectBasis(string basisId)
    {
        SelectedChartBasis = basisId;
        IsBasisModalOpen = false;

        try
        {
            HapticFeedback.Default.Perform(HapticFeedbackType.Click);
        }
        catch { }
    }

    [RelayCommand]
    public async Task LoadSummaryAsync()
    {
        if (IsBusy)
            return;

        IsBusy = true;
        ClearError();

        try
        {
            _currentSummary = await _reportService.GetMonthlySummaryAsync(SelectedYear, SelectedMonth);
            _currentExpenses = await _expenseService.GetExpensesByMonthAsync(SelectedYear, SelectedMonth);

            MonthDisplayTitle = _currentSummary.MonthName;
            TotalSpendingFormatted = _currentSummary.FormattedTotalAmount;
            TotalSpendingRaw = _currentSummary.TotalAmount;
            TotalTransactions = _currentSummary.TransactionCount;
            AverageExpenseFormatted = _currentSummary.FormattedAverageAmount;
            HasNoData = _currentSummary.TransactionCount == 0;

            CategoryBreakdown.Clear();
            foreach (var cat in _currentSummary.CategoryTotals)
            {
                CategoryBreakdown.Add(cat);
            }

            PaymentMethodBreakdown.Clear();
            foreach (var method in _currentSummary.PaymentMethodTotals)
            {
                PaymentMethodBreakdown.Add(method);
            }

            RefreshChart();
            await _smsBadgeWatcher.RefreshAsync();
            await LoadPriceTrackerAsync();
        }
        catch (Exception ex)
        {
            SetError($"Error loading summary: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void RefreshChart()
    {
        if (_currentSummary == null)
            return;

        var segments = new List<ChartSegment>();

        if (SelectedChartBasis == "Category")
        {
            // Category Breakdown (Default)
            foreach (var cat in _currentSummary.CategoryTotals)
            {
                segments.Add(new ChartSegment
                {
                    Name = cat.CategoryName,
                    TotalAmount = cat.TotalAmount,
                    Percentage = cat.Percentage,
                    Count = cat.Count,
                    Icon = cat.Icon,
                    ColorHex = cat.ColorHex
                });
            }
        }
        else if (SelectedChartBasis == "Payment Method")
        {
            // Payment Method Breakdown
            var methodColors = new Dictionary<PaymentMethod, string>
            {
                { PaymentMethod.Cash, "#34C759" },
                { PaymentMethod.Upi, "#5856D6" },
                { PaymentMethod.CreditCard, "#FF9500" },
                { PaymentMethod.DebitCard, "#0A84FF" },
                { PaymentMethod.BankTransfer, "#30B0C7" },
                { PaymentMethod.Other, "#8E8E93" }
            };

            foreach (var method in _currentSummary.PaymentMethodTotals)
            {
                var color = methodColors.TryGetValue(method.PaymentMethod, out var c) ? c : "#5856D6";
                segments.Add(new ChartSegment
                {
                    Name = method.Name,
                    TotalAmount = method.TotalAmount,
                    Percentage = method.Percentage,
                    Count = method.Count,
                    Icon = method.Icon,
                    ColorHex = color
                });
            }
        }
        else if (SelectedChartBasis == "Entry Type")
        {
            // Entry Type Breakdown (Scan & Pay vs Manual)
            var validExpenses = _currentExpenses
                .Where(e => e.Status == ExpenseStatus.Paid || e.Status == ExpenseStatus.Recorded)
                .ToList();

            var upiScanAmount = validExpenses.Where(e => e.EntryType == ExpenseEntryType.UpiScan).Sum(e => e.Amount);
            var manualAmount = validExpenses.Where(e => e.EntryType == ExpenseEntryType.Manual).Sum(e => e.Amount);
            var total = upiScanAmount + manualAmount;

            if (upiScanAmount > 0)
            {
                var pct = total > 0 ? (double)(upiScanAmount / total * 100) : 0;
                segments.Add(new ChartSegment
                {
                    Name = "Scan & Pay",
                    TotalAmount = upiScanAmount,
                    Percentage = pct,
                    Count = validExpenses.Count(e => e.EntryType == ExpenseEntryType.UpiScan),
                    Icon = "📷",
                    ColorHex = "#0A84FF"
                });
            }

            if (manualAmount > 0)
            {
                var pct = total > 0 ? (double)(manualAmount / total * 100) : 0;
                segments.Add(new ChartSegment
                {
                    Name = "Add Manually",
                    TotalAmount = manualAmount,
                    Percentage = pct,
                    Count = validExpenses.Count(e => e.EntryType == ExpenseEntryType.Manual),
                    Icon = "✍️",
                    ColorHex = "#34C759"
                });
            }
        }

        CurrentChartSegments.Clear();
        foreach (var seg in segments)
        {
            CurrentChartSegments.Add(seg);
        }

        // Recreate Donut Drawable
        ChartDrawable = new DonutChartDrawable
        {
            Segments = segments,
            TotalAmount = _currentSummary.TotalAmount,
            CenterText = _currentSummary.FormattedTotalAmount,
            CenterSubtext = SelectedChartBasis == "Category" ? "Total Spending" : $"{SelectedChartBasis}"
        };
    }

    [RelayCommand]
    public async Task OpenCsvAnalysisAsync()
    {
        await Shell.Current.GoToAsync("csvAnalysis");
    }

    [RelayCommand]
    public async Task OpenSmsReviewAsync()
    {
        await Shell.Current.GoToAsync("smsReview");
    }

    [RelayCommand]
    public async Task PreviousMonthAsync()
    {
        var currentDate = new DateTime(SelectedYear, SelectedMonth, 1).AddMonths(-1);
        SelectedYear = currentDate.Year;
        SelectedMonth = currentDate.Month;
        await LoadSummaryAsync();
    }

    [RelayCommand]
    public async Task NextMonthAsync()
    {
        var currentDate = new DateTime(SelectedYear, SelectedMonth, 1).AddMonths(1);
        SelectedYear = currentDate.Year;
        SelectedMonth = currentDate.Month;
        await LoadSummaryAsync();
    }

    [RelayCommand]
    public async Task ExportMonthAsync()
    {
        IsBusy = true;
        try
        {
            var expenses = await _expenseService.GetExpensesByMonthAsync(SelectedYear, SelectedMonth);
            if (expenses.Count == 0)
            {
                SetError("No expenses found for this month to export.");
                return;
            }

            var monthStr = new DateTime(SelectedYear, SelectedMonth, 1).ToString("yyyy_MM");
            var filePath = await _exportService.ExportExpensesToFileAsync(expenses, $"Vyaya_Expenses_{monthStr}");
            await _exportService.ShareExportedFileAsync(filePath, $"Export {MonthDisplayTitle} Expenses");
        }
        catch (Exception ex)
        {
            SetError($"Export failed: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }
}
