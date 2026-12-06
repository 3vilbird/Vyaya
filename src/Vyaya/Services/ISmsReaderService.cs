using Vyaya.Models;

namespace Vyaya.Services;

public class SmsScanSummary
{
    public int TotalMessagesScanned { get; set; }
    public int NewDraftsAdded { get; set; }
    public bool PermissionGranted { get; set; }
}

public interface ISmsReaderService
{
    event EventHandler? DraftsChanged;

    bool IsSupported { get; }

    bool IsAutoCaptureEnabled { get; set; }

    bool IsAutoScanOnOpenEnabled { get; set; }

    bool IsBackgroundSetupRecommended { get; }

    Task<bool> HasPermissionAsync();

    Task<bool> RequestPermissionAsync();

    Task<SmsScanSummary> ScanInboxAsync(int daysBack = 30);

    Task SyncAutoCaptureAsync();

    Task<List<SmsTransactionDraft>> GetPendingDraftsAsync();

    Task<int> GetPendingCountAsync();

    Task<int> GetDismissedCountAsync();

    Task<int> RestoreDismissedDraftsAsync();

    Task<Expense> ApproveDraftAsync(SmsTransactionDraft draft);

    Task DismissDraftAsync(SmsTransactionDraft draft);

    Task OpenAutostartSettingsAsync();

    Task OpenNotificationBadgeSettingsAsync();

    void MarkLiveBroadcastCaptured();

    void NotifyDraftsUpdated();
}
