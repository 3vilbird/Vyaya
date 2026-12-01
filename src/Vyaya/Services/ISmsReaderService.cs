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

    Task<bool> HasPermissionAsync();

    Task<bool> RequestPermissionAsync();

    Task<SmsScanSummary> ScanInboxAsync(int daysBack = 30);

    Task<List<SmsTransactionDraft>> GetPendingDraftsAsync();

    Task<int> GetPendingCountAsync();

    Task<Expense> ApproveDraftAsync(SmsTransactionDraft draft);

    Task DismissDraftAsync(SmsTransactionDraft draft);

    void NotifyDraftsUpdated();
}
