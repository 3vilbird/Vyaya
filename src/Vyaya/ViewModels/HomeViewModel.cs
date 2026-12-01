using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Vyaya.Models;
using Vyaya.Services;

namespace Vyaya.ViewModels;

public partial class HomeViewModel : BaseViewModel
{
    private readonly IExpenseService _expenseService;
    private readonly IExpenseReportService _reportService;
    private readonly IAppUpdateService _appUpdateService;
    private readonly ISmsReaderService _smsReaderService;
    private bool _hasCheckedForUpdates;
    private bool _updateBannerDismissed;

    [ObservableProperty]
    private string _monthlyTotal = "₹0";

    [ObservableProperty]
    private string _currentMonthName = string.Empty;

    [ObservableProperty]
    private int _transactionCount;

    [ObservableProperty]
    private string _averageExpense = "₹0";

    [ObservableProperty]
    private bool _isRefreshing;

    [ObservableProperty]
    private int _pendingSmsCount;

    [ObservableProperty]
    private string _smsActionSubtitle = "Scan & review bank deduction SMS";

    [ObservableProperty]
    private bool _hasUpdateBanner;

    [ObservableProperty]
    private bool _isUpdateDownloaded;

    [ObservableProperty]
    private bool _isUpdateDownloading;

    [ObservableProperty]
    private string _updateBannerTitle = string.Empty;

    [ObservableProperty]
    private string _updateBannerSubtitle = string.Empty;

    [ObservableProperty]
    private string _updateActionButtonText = "Update";

    public ObservableCollection<Expense> RecentExpenses { get; } = new();
    public ObservableCollection<CategoryExpenseSummary> TopCategories { get; } = new();

    public HomeViewModel(
        IExpenseService expenseService,
        IExpenseReportService reportService,
        IAppUpdateService appUpdateService,
        ISmsReaderService smsReaderService)
    {
        _expenseService = expenseService;
        _reportService = reportService;
        _appUpdateService = appUpdateService;
        _smsReaderService = smsReaderService;
        Title = "Vyaya";

        _appUpdateService.StatusChanged += OnAppUpdateStatusChanged;
        _smsReaderService.DraftsChanged += OnSmsDraftsChanged;
        ApplyUpdateStatus(_appUpdateService.CurrentStatus);
    }

    [RelayCommand]
    public async Task LoadDataAsync()
    {
        if (IsBusy)
            return;

        IsBusy = true;
        ClearError();

        try
        {
            var now = DateTime.Now;
            var summary = await _reportService.GetMonthlySummaryAsync(now.Year, now.Month);

            CurrentMonthName = summary.MonthName;
            MonthlyTotal = summary.FormattedTotalAmount;
            TransactionCount = summary.TransactionCount;
            AverageExpense = summary.FormattedAverageAmount;

            // Load Top Categories
            TopCategories.Clear();
            foreach (var cat in summary.CategoryTotals.Take(4))
            {
                TopCategories.Add(cat);
            }

            // Load Recent Expenses
            var recents = await _expenseService.GetRecentExpensesAsync(8);
            RecentExpenses.Clear();
            foreach (var exp in recents)
            {
                RecentExpenses.Add(exp);
            }

            await RefreshPendingSmsCountAsync();

            if (!_hasCheckedForUpdates)
            {
                _hasCheckedForUpdates = true;
                _ = CheckForUpdatesSilentlyAsync();
            }
        }
        catch (Exception ex)
        {
            SetError($"Error loading data: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
            IsRefreshing = false;
        }
    }

    [RelayCommand]
    public async Task AddExpenseAsync()
    {
        await Shell.Current.GoToAsync("addExpense");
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

    private async Task RefreshPendingSmsCountAsync()
    {
        try
        {
            var count = await _smsReaderService.GetPendingCountAsync();
            RunOnMainThread(() =>
            {
                PendingSmsCount = count;
                SmsActionSubtitle = count > 0
                    ? $"{count} bank deduction(s) waiting for your review"
                    : "Scan & review bank deduction SMS";
            });
        }
        catch { }
    }

    private void OnSmsDraftsChanged(object? sender, EventArgs e)
    {
        _ = RefreshPendingSmsCountAsync();
    }

    [RelayCommand]
    public async Task ViewAllExpensesAsync()
    {
        await Shell.Current.GoToAsync("///expenses");
    }

    [RelayCommand]
    public async Task ViewAnalyticsAsync()
    {
        await Shell.Current.GoToAsync("///analytics");
    }

    [RelayCommand]
    public async Task ExpenseSelectedAsync(Expense? expense)
    {
        if (expense == null)
            return;

        var navParams = new Dictionary<string, object>
        {
            { "Expense", expense }
        };
        await Shell.Current.GoToAsync("expenseDetail", navParams);
    }

    [RelayCommand]
    public async Task TriggerAppUpdateAsync()
    {
        var state = _appUpdateService.CurrentStatus.State;
        if (state == AppUpdateAvailabilityState.UpdateDownloaded)
        {
            await _appUpdateService.CompleteUpdateAsync();
        }
        else if (state == AppUpdateAvailabilityState.UpdateAvailable)
        {
            var started = await _appUpdateService.StartInAppUpdateAsync(immediate: false);
            if (!started)
            {
                await _appUpdateService.OpenStorePageAsync();
            }
        }
    }

    [RelayCommand]
    public void DismissUpdateBanner()
    {
        _updateBannerDismissed = true;
        HasUpdateBanner = false;
    }

    private async Task CheckForUpdatesSilentlyAsync()
    {
        try
        {
            var result = await _appUpdateService.CheckForUpdateAsync(userInitiated: false);
            RunOnMainThread(() => ApplyUpdateStatus(result));
        }
        catch { }
    }

    private void OnAppUpdateStatusChanged(object? sender, AppUpdateInfoResult result)
    {
        RunOnMainThread(() => ApplyUpdateStatus(result));
    }

    private void ApplyUpdateStatus(AppUpdateInfoResult status)
    {
        switch (status.State)
        {
            case AppUpdateAvailabilityState.UpdateAvailable:
                if (_updateBannerDismissed)
                {
                    HasUpdateBanner = false;
                    return;
                }
                IsUpdateDownloaded = false;
                IsUpdateDownloading = false;
                UpdateBannerTitle = "Update Available";
                UpdateBannerSubtitle = status.AvailableVersionCode.HasValue
                    ? $"Version build {status.AvailableVersionCode} is ready on Google Play"
                    : "A newer version of Vyaya is ready to install";
                UpdateActionButtonText = "Update";
                HasUpdateBanner = true;
                break;

            case AppUpdateAvailabilityState.UpdateDownloading:
                IsUpdateDownloaded = false;
                IsUpdateDownloading = true;
                UpdateBannerTitle = "Downloading Update...";
                UpdateBannerSubtitle = status.TotalBytesToDownload > 0
                    ? $"{status.ProgressPercentage}% downloaded"
                    : "Updating Vyaya in the background";
                UpdateActionButtonText = $"{status.ProgressPercentage}%";
                HasUpdateBanner = true;
                break;

            case AppUpdateAvailabilityState.UpdateDownloaded:
                _updateBannerDismissed = false;
                IsUpdateDownloaded = true;
                IsUpdateDownloading = false;
                UpdateBannerTitle = "Update Ready to Install";
                UpdateBannerSubtitle = "Restart Vyaya to finish applying the update";
                UpdateActionButtonText = "Restart";
                HasUpdateBanner = true;
                break;

            default:
                IsUpdateDownloaded = false;
                IsUpdateDownloading = false;
                HasUpdateBanner = false;
                break;
        }
    }

    private static void RunOnMainThread(Action action)
    {
        try
        {
            if (MainThread.IsMainThread)
                action();
            else
                MainThread.BeginInvokeOnMainThread(action);
        }
        catch
        {
            action();
        }
    }
}
