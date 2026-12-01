using Android;
using Android.Provider;
using Vyaya.Models;
using Vyaya.Services;

namespace Vyaya.Platforms.Android;

public class SmsReadAndReceivePermission : Permissions.BasePlatformPermission
{
    public override (string androidPermission, bool isRuntime)[] RequiredPermissions => new[]
    {
        (Manifest.Permission.ReadSms, true),
        (Manifest.Permission.ReceiveSms, true)
    };
}

public class AndroidSmsReaderService : ISmsReaderService
{
    public const string AutoCapturePrefKey = "SmsAutoCaptureEnabled";

    private readonly SmsReviewCoordinator _coordinator;
    private readonly IBankSmsParser _parser;

    public event EventHandler? DraftsChanged;

    public bool IsSupported => true;

    public bool IsAutoCaptureEnabled
    {
        get => Preferences.Default.Get(AutoCapturePrefKey, true);
        set => Preferences.Default.Set(AutoCapturePrefKey, value);
    }

    public AndroidSmsReaderService(SmsReviewCoordinator coordinator, IBankSmsParser parser)
    {
        _coordinator = coordinator;
        _parser = parser;
    }

    public async Task<bool> HasPermissionAsync()
    {
        var status = await Permissions.CheckStatusAsync<SmsReadAndReceivePermission>();
        return status == PermissionStatus.Granted;
    }

    public async Task<bool> RequestPermissionAsync()
    {
        var status = await Permissions.CheckStatusAsync<SmsReadAndReceivePermission>();
        if (status == PermissionStatus.Granted)
            return true;

        status = await Permissions.RequestAsync<SmsReadAndReceivePermission>();
        return status == PermissionStatus.Granted;
    }

    public async Task<SmsScanSummary> ScanInboxAsync(int daysBack = 30)
    {
        bool granted = await HasPermissionAsync();
        if (!granted)
        {
            return new SmsScanSummary { PermissionGranted = false };
        }

        var categoryMeta = await _coordinator.GetCategoryMapAsync();

        var (scannedCount, parsedDrafts) = await Task.Run(() =>
        {
            var drafts = new List<SmsTransactionDraft>();
            int scanned = 0;

            var resolver = Platform.AppContext.ContentResolver;
            var inboxUri = Telephony.Sms.Inbox.ContentUri;
            if (resolver == null || inboxUri == null)
                return (0, drafts);

            long cutoffMillis = DateTimeOffset.UtcNow.AddDays(-Math.Max(1, daysBack)).ToUnixTimeMilliseconds();
            string[] projection = { "_id", "address", "body", "date" };
            string selection = "date >= ?";
            string[] selectionArgs = { cutoffMillis.ToString() };

            using var cursor = resolver.Query(inboxUri, projection, selection, selectionArgs, "date DESC");
            if (cursor == null)
                return (0, drafts);

            int addrIdx = cursor.GetColumnIndex("address");
            int bodyIdx = cursor.GetColumnIndex("body");
            int dateIdx = cursor.GetColumnIndex("date");

            while (cursor.MoveToNext())
            {
                scanned++;
                string sender = addrIdx >= 0 ? (cursor.GetString(addrIdx) ?? string.Empty) : string.Empty;
                string body = bodyIdx >= 0 ? (cursor.GetString(bodyIdx) ?? string.Empty) : string.Empty;
                long millis = dateIdx >= 0 ? cursor.GetLong(dateIdx) : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

                var receivedUtc = DateTimeOffset.FromUnixTimeMilliseconds(millis).UtcDateTime;
                var draft = _parser.TryParseDebitSms(sender, body, receivedUtc, categoryMeta);
                if (draft != null)
                {
                    drafts.Add(draft);
                }
            }

            return (scanned, drafts);
        });

        int added = parsedDrafts.Count > 0
            ? await _coordinator.SaveParsedDraftsAsync(parsedDrafts)
            : 0;

        if (added > 0)
        {
            NotifyDraftsUpdated();
        }

        return new SmsScanSummary
        {
            PermissionGranted = true,
            TotalMessagesScanned = scannedCount,
            NewDraftsAdded = added
        };
    }

    public Task<List<SmsTransactionDraft>> GetPendingDraftsAsync() =>
        _coordinator.GetPendingDraftsAsync();

    public Task<int> GetPendingCountAsync() =>
        _coordinator.GetPendingCountAsync();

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

    public void NotifyDraftsUpdated()
    {
        DraftsChanged?.Invoke(this, EventArgs.Empty);
    }
}
