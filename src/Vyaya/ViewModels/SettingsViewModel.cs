using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Vyaya.Data;
using Vyaya.Models;
using Vyaya.Services;

namespace Vyaya.ViewModels;

public partial class SettingsViewModel : BaseViewModel
{
    private readonly IExpenseService _expenseService;
    private readonly IExpenseRepository _expenseRepository;
    private readonly IExportService _exportService;
    private readonly IAppUpdateService _appUpdateService;
    private readonly SmsPendingBadgeWatcher _smsBadgeWatcher;
    private readonly ILocalWebServerService _localWebServerService;
    [ObservableProperty]
    private bool _isWebServerRunning;

    [ObservableProperty]
    private bool _isWebServerBusy;

    [ObservableProperty]
    private string _webServerStatusText = "Off — only reachable when started on your Wi-Fi.";

    [ObservableProperty]
    private string _webServerUrl = string.Empty;

    [ObservableProperty]
    private string _webServerPin = string.Empty;

    [ObservableProperty]
    private string _webServerButtonText = "Start Web Server";

    [ObservableProperty]
    private int _totalExpensesCount;

    [ObservableProperty]
    private string _totalLifetimeSpend = "₹0";

    [ObservableProperty]
    private string _databasePath = string.Empty;

    [ObservableProperty]
    private string _displayVersion = string.Empty;

    [ObservableProperty]
    private string _appVersion = string.Empty;

    [ObservableProperty]
    private string _updateStatusText = "Tap below to check Google Play";

    [ObservableProperty]
    private string _updateButtonText = "Check for Updates 🔄";

    [ObservableProperty]
    private bool _isCheckingForUpdate;

    [ObservableProperty]
    private bool _showOpenPlayStoreFallback;

    [ObservableProperty]
    private int _pendingSmsReviewCount;

    public bool IsDebugSimulationSupported => _appUpdateService.IsDebugSimulationSupported;

    public SettingsViewModel(
        IExpenseService expenseService,
        IExpenseRepository expenseRepository,
        IExportService exportService,
        IAppUpdateService appUpdateService,
        ISmsReaderService smsReaderService,
        ILocalWebServerService localWebServerService)
    {
        _expenseService = expenseService;
        _expenseRepository = expenseRepository;
        _exportService = exportService;
        _appUpdateService = appUpdateService;
        _localWebServerService = localWebServerService;
        _smsBadgeWatcher = new SmsPendingBadgeWatcher(smsReaderService, count => PendingSmsReviewCount = count);
        Title = "Settings & Export";

        _appUpdateService.StatusChanged += OnAppUpdateStatusChanged;
        _localWebServerService.StatusChanged += OnWebServerStatusChanged;
        _localWebServerService.DataChanged += OnWebServerDataChanged;
        LoadAppVersionInfo();
        ApplyUpdateStatus(_appUpdateService.CurrentStatus);
        ApplyWebServerStatus(_localWebServerService.CurrentStatus);
    }

    private void LoadAppVersionInfo()
    {
        try
        {
            DisplayVersion = AppInfo.Current.VersionString;
            AppVersion = AppInfo.Current.BuildString;
        }
        catch
        {
            DisplayVersion = typeof(SettingsViewModel).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
            AppVersion = "-";
        }
    }

    [RelayCommand]
    public async Task LoadInfoAsync()
    {
        ClearError();
        try
        {
            var count = await _expenseRepository.GetCountAsync();
            TotalExpensesCount = count;

            var all = await _expenseService.GetAllExpensesAsync();
            var validExpenses = all.Where(e => e.Status == ExpenseStatus.Paid || e.Status == ExpenseStatus.Recorded);
            var sum = validExpenses.Sum(e => e.Amount);

            var culture = new CultureInfo("en-IN");
            TotalLifetimeSpend = sum % 1 == 0
                ? $"₹{sum.ToString("N0", culture)}"
                : $"₹{sum.ToString("N2", culture)}";

            try
            {
                DatabasePath = Path.Combine(FileSystem.AppDataDirectory, "vyaya_expenses.db3");
            }
            catch
            {
                DatabasePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "vyaya_expenses.db3");
            }
            await _smsBadgeWatcher.RefreshAsync();
        }
        catch (Exception ex)
        {
            SetError($"Error reading settings: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task ExportAllExpensesAsync()
    {
        IsBusy = true;
        try
        {
            var expenses = await _expenseService.GetAllExpensesAsync();
            if (expenses.Count == 0)
            {
                SetError("No expenses recorded yet to export.");
                return;
            }

            var filePath = await _exportService.ExportExpensesToFileAsync(expenses, "Vyaya_All_Expenses");
            await _exportService.ShareExportedFileAsync(filePath, "Export All Vyaya Expenses");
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
    public async Task ClearAllDataAsync()
    {
        if (Shell.Current == null)
            return;

        var confirmed = await Shell.Current.DisplayAlertAsync(
            "⚠️ Reset All Data",
            "Are you sure you want to delete ALL expense records? This action is permanent and cannot be undone.",
            "Delete All",
            "Cancel"
        );

        if (confirmed)
        {
            await _expenseRepository.ClearAllAsync();
            await LoadInfoAsync();
            await Shell.Current.DisplayAlertAsync("Database Cleared", "All local expenses have been removed.", "OK");
        }
    }

    [RelayCommand]
    public async Task CheckOrApplyUpdateAsync()
    {
        if (IsCheckingForUpdate)
            return;

        var currentState = _appUpdateService.CurrentStatus.State;

        if (currentState == AppUpdateAvailabilityState.UpdateDownloaded)
        {
            await _appUpdateService.CompleteUpdateAsync();
            return;
        }

        if (currentState == AppUpdateAvailabilityState.UpdateAvailable)
        {
            var started = await _appUpdateService.StartInAppUpdateAsync(immediate: false);
            if (!started)
            {
                ShowOpenPlayStoreFallback = true;
                UpdateStatusText = "Could not launch in-app updater. You can open Google Play directly.";
            }
            return;
        }

        IsCheckingForUpdate = true;
        UpdateStatusText = "Checking Google Play for updates...";
        try
        {
            var result = await _appUpdateService.CheckForUpdateAsync(userInitiated: true);
            ApplyUpdateStatus(result);

            if (result.State == AppUpdateAvailabilityState.UpdateAvailable)
            {
                await _appUpdateService.StartInAppUpdateAsync(immediate: false);
            }
        }
        finally
        {
            IsCheckingForUpdate = false;
        }
    }

    [RelayCommand]
    public async Task OpenPlayStoreAsync()
    {
        await _appUpdateService.OpenStorePageAsync();
    }

    [RelayCommand]
    public async Task SimulateUpdateAsync()
    {
        await _appUpdateService.SimulateUpdateAvailableAsync();
        UpdateStatusText = "Simulated update ready! Tap 'Update Now' below or check the Home tab banner.";
    }

    [RelayCommand]
    public async Task ToggleWebServerAsync()
    {
        if (IsWebServerBusy)
            return;

        IsWebServerBusy = true;
        try
        {
            if (_localWebServerService.IsRunning)
            {
                await _localWebServerService.StopAsync();
            }
            else
            {
                var status = await _localWebServerService.StartAsync(port: 8080);
                ApplyWebServerStatus(status);
            }
        }
        finally
        {
            IsWebServerBusy = false;
        }
    }

    [RelayCommand]
    public async Task CopyWebServerUrlAsync()
    {
        if (string.IsNullOrWhiteSpace(WebServerUrl))
            return;

        try
        {
            await Clipboard.Default.SetTextAsync(WebServerUrl);
            WebServerStatusText = $"Copied {WebServerUrl} to clipboard.";
        }
        catch { }
    }

    private void OnWebServerDataChanged(object? sender, EventArgs e)
    {
        try
        {
            if (MainThread.IsMainThread)
                _ = LoadInfoAsync();
            else
                MainThread.BeginInvokeOnMainThread(() => _ = LoadInfoAsync());
        }
        catch
        {
            _ = LoadInfoAsync();
        }
    }

    private void OnWebServerStatusChanged(object? sender, LocalWebServerStatus status)
    {
        try
        {
            if (MainThread.IsMainThread)
                ApplyWebServerStatus(status);
            else
                MainThread.BeginInvokeOnMainThread(() => ApplyWebServerStatus(status));
        }
        catch
        {
            ApplyWebServerStatus(status);
        }
    }

    private void ApplyWebServerStatus(LocalWebServerStatus status)
    {
        IsWebServerRunning = status.IsRunning;
        WebServerUrl = status.Url ?? string.Empty;
        WebServerPin = status.PinCode ?? string.Empty;
        WebServerStatusText = string.IsNullOrWhiteSpace(status.Message)
            ? "Web server is stopped."
            : status.Message;

        WebServerButtonText = status.State switch
        {
            LocalWebServerState.Running => "Stop Web Server",
            LocalWebServerState.Starting => "Starting...",
            _ => "Start Web Server"
        };
    }

    private void OnAppUpdateStatusChanged(object? sender, AppUpdateInfoResult result)
    {
        try
        {
            if (MainThread.IsMainThread)
                ApplyUpdateStatus(result);
            else
                MainThread.BeginInvokeOnMainThread(() => ApplyUpdateStatus(result));
        }
        catch
        {
            ApplyUpdateStatus(result);
        }
    }

    private void ApplyUpdateStatus(AppUpdateInfoResult status)
    {
        UpdateStatusText = string.IsNullOrWhiteSpace(status.Message) ? "Tap below to check Google Play" : status.Message;
        ShowOpenPlayStoreFallback = status.State == AppUpdateAvailabilityState.NotSupported;

        UpdateButtonText = status.State switch
        {
            AppUpdateAvailabilityState.UpdateAvailable => "Update Now ⬇️",
            AppUpdateAvailabilityState.UpdateDownloading => $"Downloading ({status.ProgressPercentage}%)...",
            AppUpdateAvailabilityState.UpdateDownloaded => "Restart & Install ✅",
            _ => "Check for Updates 🔄"
        };
    }
}
