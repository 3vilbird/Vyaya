using Vyaya.Models;

namespace Vyaya.Services;

public class DefaultSmsReaderService : ISmsReaderService
{
    public const string AutoCapturePrefKey = "SmsAutoCaptureEnabled";

    private readonly SmsReviewCoordinator _coordinator;

    public event EventHandler? DraftsChanged;

    public bool IsSupported => false;

    public bool IsAutoCaptureEnabled { get; set; }

    public bool IsAutoScanOnOpenEnabled { get; set; } = true;

    public bool IsBackgroundSetupRecommended => false;

    public DefaultSmsReaderService(SmsReviewCoordinator coordinator)
    {
        _coordinator = coordinator;
    }

    public Task<bool> HasPermissionAsync() => Task.FromResult(false);

    public Task<bool> RequestPermissionAsync() => Task.FromResult(false);

    public Task<SmsScanSummary> ScanInboxAsync(int daysBack = 30) =>
        Task.FromResult(new SmsScanSummary { PermissionGranted = false });

    public Task SyncAutoCaptureAsync() => Task.CompletedTask;

    public Task<List<SmsTransactionDraft>> GetPendingDraftsAsync() =>
        _coordinator.GetPendingDraftsAsync();

    public Task<int> GetPendingCountAsync() =>
        _coordinator.GetPendingCountAsync();

    public Task<int> GetDismissedCountAsync() =>
        _coordinator.GetDismissedCountAsync();

    public async Task<int> RestoreDismissedDraftsAsync()
    {
        int restored = await _coordinator.RestoreDismissedDraftsAsync();
        if (restored > 0)
            NotifyDraftsUpdated();
        return restored;
    }

    public async Task<Expense> ApproveDraftAsync(SmsTransactionDraft draft)
    {
        var expense = await _coordinator.ApproveDraftAsync(draft);
        NotifyDraftsUpdated();
        return expense;
    }

    public async Task DismissDraftAsync(SmsTransactionDraft draft)
    {
        await _coordinator.DismissDraftAsync(draft);
        NotifyDraftsUpdated();
    }

    public Task OpenAutostartSettingsAsync() => Task.CompletedTask;

    public Task OpenNotificationBadgeSettingsAsync() => Task.CompletedTask;

    public void MarkLiveBroadcastCaptured() { }

    public void NotifyDraftsUpdated()
    {
        DraftsChanged?.Invoke(this, EventArgs.Empty);
    }
}
