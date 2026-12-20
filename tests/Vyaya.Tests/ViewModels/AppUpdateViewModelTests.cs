using Vyaya.Models;
using Vyaya.Services;
using Vyaya.Tests.Services;
using Vyaya.ViewModels;
using Xunit;

namespace Vyaya.Tests.ViewModels;

public class MockAppUpdateService : IAppUpdateService
{
    public event EventHandler<AppUpdateInfoResult>? StatusChanged;

    public AppUpdateInfoResult CurrentStatus { get; private set; } = new()
    {
        State = AppUpdateAvailabilityState.Unknown,
        Message = "Initial"
    };

    public AppUpdateInfoResult NextCheckResult { get; set; } = new()
    {
        State = AppUpdateAvailabilityState.UpToDate,
        Message = "Up to date"
    };

    public bool StartInAppUpdateCalled { get; private set; }
    public bool CompleteUpdateCalled { get; private set; }
    public bool OpenStorePageCalled { get; private set; }
    public bool StartInAppUpdateReturnValue { get; set; } = true;
    public bool IsDebugSimulationSupported => false;

    public void EmitStatus(AppUpdateInfoResult status)
    {
        CurrentStatus = status;
        StatusChanged?.Invoke(this, status);
    }

    public Task<AppUpdateInfoResult> CheckForUpdateAsync(bool userInitiated = false)
    {
        EmitStatus(NextCheckResult);
        return Task.FromResult(NextCheckResult);
    }

    public Task<bool> StartInAppUpdateAsync(bool immediate = false)
    {
        StartInAppUpdateCalled = true;
        return Task.FromResult(StartInAppUpdateReturnValue);
    }

    public Task CompleteUpdateAsync()
    {
        CompleteUpdateCalled = true;
        return Task.CompletedTask;
    }

    public Task OpenStorePageAsync()
    {
        OpenStorePageCalled = true;
        return Task.CompletedTask;
    }

    public Task SimulateUpdateAvailableAsync() => Task.CompletedTask;
}

public class MockExportService : IExportService
{
    public Task<string> GenerateExportCsvAsync(List<Expense> expenses) => Task.FromResult(string.Empty);
    public Task<string> ExportExpensesToFileAsync(List<Expense> expenses, string fileNamePrefix = "Vyaya_Expenses") => Task.FromResult(string.Empty);
    public Task<bool> ShareExportedFileAsync(string filePath, string title = "Export Expenses") => Task.FromResult(true);
}

public class MockSmsReaderService : ISmsReaderService
{
    public event EventHandler? DraftsChanged;
    public bool IsSupported => true;
    public bool IsAutoCaptureEnabled { get; set; }
    public bool IsAutoScanOnOpenEnabled { get; set; } = true;
    public bool IsBackgroundSetupRecommended => false;
    public int PendingCount { get; set; }

    public Task<bool> HasPermissionAsync() => Task.FromResult(false);
    public Task<bool> RequestPermissionAsync() => Task.FromResult(false);
    public Task<SmsScanSummary> ScanInboxAsync(int daysBack = 30) => Task.FromResult(new SmsScanSummary());
    public Task SyncAutoCaptureAsync() => Task.CompletedTask;
    public Task<List<SmsTransactionDraft>> GetPendingDraftsAsync() => Task.FromResult(new List<SmsTransactionDraft>());
    public Task<int> GetPendingCountAsync() => Task.FromResult(PendingCount);
    public Task<int> GetDismissedCountAsync() => Task.FromResult(0);
    public Task<int> RestoreDismissedDraftsAsync() => Task.FromResult(0);
    public Task<Expense> ApproveDraftAsync(SmsTransactionDraft draft) => Task.FromResult(new Expense());
    public Task DismissDraftAsync(SmsTransactionDraft draft) => Task.CompletedTask;
    public Task OpenAutostartSettingsAsync() => Task.CompletedTask;
    public Task OpenNotificationBadgeSettingsAsync() => Task.CompletedTask;
    public void MarkLiveBroadcastCaptured() { }
    public void NotifyDraftsUpdated() => DraftsChanged?.Invoke(this, EventArgs.Empty);
}

public class MockLocalWebServerService : ILocalWebServerService
{
    public event EventHandler<LocalWebServerStatus>? StatusChanged;
    public event EventHandler? DataChanged;
    public LocalWebServerStatus CurrentStatus { get; private set; } = new();
    public bool IsRunning => CurrentStatus.IsRunning;

    public void NotifyDataChanged() => DataChanged?.Invoke(this, EventArgs.Empty);

    public Task<LocalWebServerStatus> StartAsync(int port = 8080)
    {
        CurrentStatus = new LocalWebServerStatus
        {
            State = LocalWebServerState.Running,
            IpAddress = "192.168.1.10",
            Port = port,
            Url = $"http://192.168.1.10:{port}",
            PinCode = "123456",
            Message = $"Running at http://192.168.1.10:{port}"
        };
        StatusChanged?.Invoke(this, CurrentStatus);
        return Task.FromResult(CurrentStatus);
    }

    public Task StopAsync()
    {
        CurrentStatus = new LocalWebServerStatus();
        StatusChanged?.Invoke(this, CurrentStatus);
        return Task.CompletedTask;
    }
}

public class AppUpdateViewModelTests
{
    [Fact]
    public async Task HomeViewModel_ShowsBannerOnUpdateAvailable_AndTriggersInAppUpdate()
    {
        var expenseRepo = new MockExpenseRepository();
        var catRepo = new MockCategoryRepository();
        var expenseService = new ExpenseService(expenseRepo);
        var reportService = new ExpenseReportService(expenseRepo, catRepo);
        var updateService = new MockAppUpdateService();
        var smsService = new MockSmsReaderService();

        var vm = new HomeViewModel(expenseService, reportService, updateService, smsService, new MockLocalWebServerService());
        Assert.False(vm.HasUpdateBanner);

        updateService.EmitStatus(new AppUpdateInfoResult
        {
            State = AppUpdateAvailabilityState.UpdateAvailable,
            AvailableVersionCode = 6,
            Message = "New update available"
        });

        Assert.True(vm.HasUpdateBanner);
        Assert.Equal("Update Available", vm.UpdateBannerTitle);
        Assert.Equal("Update", vm.UpdateActionButtonText);

        await vm.TriggerAppUpdateAsync();
        Assert.True(updateService.StartInAppUpdateCalled);
    }

    [Fact]
    public async Task HomeViewModel_DismissesAvailableBanner_ButReshowsWhenDownloaded()
    {
        var expenseRepo = new MockExpenseRepository();
        var catRepo = new MockCategoryRepository();
        var updateService = new MockAppUpdateService();
        var vm = new HomeViewModel(new ExpenseService(expenseRepo), new ExpenseReportService(expenseRepo, catRepo), updateService, new MockSmsReaderService(), new MockLocalWebServerService());

        updateService.EmitStatus(new AppUpdateInfoResult
        {
            State = AppUpdateAvailabilityState.UpdateAvailable,
            AvailableVersionCode = 6
        });
        Assert.True(vm.HasUpdateBanner);

        vm.DismissUpdateBanner();
        Assert.False(vm.HasUpdateBanner);

        // Once download finishes, banner should appear with Restart button
        updateService.EmitStatus(new AppUpdateInfoResult
        {
            State = AppUpdateAvailabilityState.UpdateDownloaded,
            AvailableVersionCode = 6
        });
        Assert.True(vm.HasUpdateBanner);
        Assert.True(vm.IsUpdateDownloaded);
        Assert.Equal("Restart", vm.UpdateActionButtonText);

        await vm.TriggerAppUpdateAsync();
        Assert.True(updateService.CompleteUpdateCalled);
    }

    [Fact]
    public async Task SettingsViewModel_CheckForUpdate_TriggersFlowWhenAvailable_AndFallbackWhenNotSupported()
    {
        var expenseRepo = new MockExpenseRepository();
        var updateService = new MockAppUpdateService();
        var vm = new SettingsViewModel(new ExpenseService(expenseRepo), expenseRepo, new MockExportService(), updateService, new MockSmsReaderService(), new MockLocalWebServerService());

        updateService.NextCheckResult = new AppUpdateInfoResult
        {
            State = AppUpdateAvailabilityState.UpdateAvailable,
            AvailableVersionCode = 7,
            Message = "A new update is available on Google Play."
        };

        await vm.CheckOrApplyUpdateAsync();
        Assert.True(updateService.StartInAppUpdateCalled);
        Assert.Equal("Update Now ⬇️", vm.UpdateButtonText);
        Assert.False(vm.ShowOpenPlayStoreFallback);

        // Sideloaded / not Play-owned exposes Play Store fallback button
        updateService.EmitStatus(new AppUpdateInfoResult
        {
            State = AppUpdateAvailabilityState.NotSupported,
            Message = "In-app updates require installation from Google Play."
        });
        Assert.True(vm.ShowOpenPlayStoreFallback);
    }

    [Fact]
    public void AppUpdateInfoResult_ComputesProgressPercentageSafely()
    {
        var downloading = new AppUpdateInfoResult
        {
            State = AppUpdateAvailabilityState.UpdateDownloading,
            BytesDownloaded = 250,
            TotalBytesToDownload = 1000
        };
        Assert.Equal(25, downloading.ProgressPercentage);

        var zeroTotal = new AppUpdateInfoResult
        {
            State = AppUpdateAvailabilityState.UpdateDownloading,
            BytesDownloaded = 0,
            TotalBytesToDownload = 0
        };
        Assert.Equal(0, zeroTotal.ProgressPercentage);
    }

    [Fact]
    public async Task MainTabViewModels_KeepPendingSmsBadgeCountSynced()
    {
        var expenseRepo = new MockExpenseRepository();
        var catRepo = new MockCategoryRepository();
        var expenseService = new ExpenseService(expenseRepo);
        var categoryService = new CategoryService(catRepo);
        var reportService = new ExpenseReportService(expenseRepo, catRepo);
        var smsService = new MockSmsReaderService { PendingCount = 2 };

        var webServerService = new MockLocalWebServerService();
        var homeVm = new HomeViewModel(expenseService, reportService, new MockAppUpdateService(), smsService, webServerService);
        var expensesVm = new ExpensesViewModel(expenseService, categoryService, smsService, webServerService);
        var analyticsVm = new MonthlySummaryViewModel(reportService, expenseService, new MockExportService(), smsService, webServerService);
        var settingsVm = new SettingsViewModel(expenseService, expenseRepo, new MockExportService(), new MockAppUpdateService(), smsService, webServerService);

        await homeVm.LoadDataAsync();
        await expensesVm.LoadExpensesAsync();
        await analyticsVm.LoadSummaryAsync();
        await settingsVm.LoadInfoAsync();

        Assert.Equal(2, homeVm.PendingSmsCount);
        Assert.Equal(2, expensesVm.PendingSmsCount);
        Assert.Equal(2, analyticsVm.PendingSmsCount);
        Assert.Equal(2, settingsVm.PendingSmsReviewCount);

        smsService.PendingCount = 5;
        smsService.NotifyDraftsUpdated();
        await Task.Delay(50);

        Assert.Equal(5, homeVm.PendingSmsCount);
        Assert.Equal(5, expensesVm.PendingSmsCount);
        Assert.Equal(5, analyticsVm.PendingSmsCount);
        Assert.Equal(5, settingsVm.PendingSmsReviewCount);
    }
}
