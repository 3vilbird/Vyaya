using Android;
using Android.Content;
using Android.Database;
using Android.OS;
using Android.Provider;
using Vyaya.Models;
using Vyaya.Services;
using AndroidNet = Android.Net;
using AndroidSettings = Android.Provider.Settings;

namespace Vyaya.Platforms.Android;

public class SmsReadAndReceivePermission : Permissions.BasePlatformPermission
{
    public override (string androidPermission, bool isRuntime)[] RequiredPermissions => new[]
    {
        (Manifest.Permission.ReadSms, true),
        (Manifest.Permission.ReceiveSms, true)
    };
}

public class PostNotificationsPermission : Permissions.BasePlatformPermission
{
    public override (string androidPermission, bool isRuntime)[] RequiredPermissions =>
        OperatingSystem.IsAndroidVersionAtLeast(33)
            ? new[] { (Manifest.Permission.PostNotifications, true) }
            : Array.Empty<(string, bool)>();
}

public class AndroidSmsReaderService : ISmsReaderService
{
    public const string AutoCapturePrefKey = "SmsAutoCaptureEnabled";
    public const string AutoScanOnOpenPrefKey = "SmsAutoScanOnOpenEnabled";
    private const string NotificationPromptedPrefKey = "SmsNotificationPermissionPrompted";

    private readonly SmsReviewCoordinator _coordinator;
    private readonly IBankSmsParser _parser;
    private readonly SemaphoreSlim _scanLock = new(1, 1);

    private SmsInboxContentObserver? _inboxObserver;
    private CancellationTokenSource? _observerDebounceCts;
    private DateTime _lastAutoSyncUtc = DateTime.MinValue;
    private DateTime _lastLiveBroadcastUtc = DateTime.MinValue;

    public event EventHandler? DraftsChanged;

    public bool IsSupported => true;

    public bool IsAutoCaptureEnabled
    {
        get => Preferences.Default.Get(AutoCapturePrefKey, true);
        set
        {
            Preferences.Default.Set(AutoCapturePrefKey, value);
            if (value)
            {
                _ = SyncAutoCaptureAsync();
            }
            else
            {
                UnregisterInboxObserver();
            }
        }
    }

    public bool IsAutoScanOnOpenEnabled
    {
        get => Preferences.Default.Get(AutoScanOnOpenPrefKey, true);
        set
        {
            Preferences.Default.Set(AutoScanOnOpenPrefKey, value);
            if (value)
            {
                _ = SyncAutoCaptureAsync();
            }
        }
    }

    public bool IsBackgroundSetupRecommended
    {
        get
        {
            var mfg = Build.Manufacturer ?? string.Empty;
            var brand = Build.Brand ?? string.Empty;
            return mfg.Contains("Xiaomi", StringComparison.OrdinalIgnoreCase)
                || mfg.Contains("Redmi", StringComparison.OrdinalIgnoreCase)
                || mfg.Contains("POCO", StringComparison.OrdinalIgnoreCase)
                || brand.Contains("Xiaomi", StringComparison.OrdinalIgnoreCase)
                || brand.Contains("Redmi", StringComparison.OrdinalIgnoreCase)
                || brand.Contains("POCO", StringComparison.OrdinalIgnoreCase);
        }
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
        if (status != PermissionStatus.Granted)
        {
            status = await Permissions.RequestAsync<SmsReadAndReceivePermission>();
        }

        if (status == PermissionStatus.Granted)
        {
            await RequestNotificationBadgePermissionOnceAsync();
            EnsureInboxObserverRegistered();
            return true;
        }

        return false;
    }

    public async Task SyncAutoCaptureAsync()
    {
        try
        {
            if (await HasPermissionAsync())
            {
                if (IsAutoCaptureEnabled)
                {
                    EnsureInboxObserverRegistered();
                }

                if (IsAutoScanOnOpenEnabled)
                {
                    var now = DateTime.UtcNow;
                    if ((now - _lastAutoSyncUtc).TotalSeconds >= 2)
                    {
                        _lastAutoSyncUtc = now;
                        await ScanInboxInternalAsync(daysBack: 7);
                        return;
                    }
                }
            }

            await SyncBadgeAfterMutationAsync();
            NotifyDraftsUpdated();
        }
        catch (Exception ex)
        {
            global::Android.Util.Log.Warn("VyayaSms", $"SyncAutoCaptureAsync failed: {ex.Message}");
        }
    }

    public async Task<SmsScanSummary> ScanInboxAsync(int daysBack = 30)
    {
        bool granted = await HasPermissionAsync();
        if (!granted)
        {
            return new SmsScanSummary { PermissionGranted = false };
        }

        await RequestNotificationBadgePermissionOnceAsync();
        if (IsAutoCaptureEnabled)
        {
            EnsureInboxObserverRegistered();
        }

        return await ScanInboxInternalAsync(daysBack);
    }

    private async Task<SmsScanSummary> ScanInboxInternalAsync(int daysBack)
    {
        await _scanLock.WaitAsync();
        try
        {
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

                try
                {
                    int addrIdx = cursor.GetColumnIndex("address");
                    int bodyIdx = cursor.GetColumnIndex("body");
                    int dateIdx = cursor.GetColumnIndex("date");

                    var reasonCounts = new Dictionary<string, int>(StringComparer.Ordinal);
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
                        else if (_parser is BankSmsParser diagParser)
                        {
                            var reason = diagParser.DiagnoseRejectionReason(body);
                            reasonCounts[reason] = reasonCounts.GetValueOrDefault(reason) + 1;
                        }
                    }

                    if (reasonCounts.Count > 0)
                    {
                        global::Android.Util.Log.Info("VyayaSms", "Skipped reasons: " + string.Join(", ", reasonCounts.Select(kv => $"{kv.Key}={kv.Value}")));
                    }
                }
                finally
                {
                    cursor.Close();
                }

                return (scanned, drafts);
            });

            int added = parsedDrafts.Count > 0
                ? await _coordinator.SaveParsedDraftsAsync(parsedDrafts)
                : 0;

            var pending = await _coordinator.GetPendingDraftsAsync();
            SmsBadgeNotificationManager.SyncBadge(Platform.AppContext, pending.Count, pending.FirstOrDefault());
            global::Android.Util.Log.Info("VyayaSms", $"ScanInboxInternal(days={daysBack}): scanned={scannedCount}, parsed={parsedDrafts.Count}, added={added}, pending={pending.Count}");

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
        finally
        {
            _scanLock.Release();
        }
    }

    public Task<List<SmsTransactionDraft>> GetPendingDraftsAsync() =>
        _coordinator.GetPendingDraftsAsync();

    public Task<int> GetPendingCountAsync() =>
        _coordinator.GetPendingCountAsync();

    public Task<int> GetDismissedCountAsync() =>
        _coordinator.GetDismissedCountAsync();

    public async Task<int> RestoreDismissedDraftsAsync()
    {
        int restored = await _coordinator.RestoreDismissedDraftsAsync();
        await SyncBadgeAfterMutationAsync();
        if (restored > 0)
            NotifyDraftsUpdated();
        return restored;
    }

    public async Task<Expense> ApproveDraftAsync(SmsTransactionDraft draft)
    {
        var expense = await _coordinator.ApproveDraftAsync(draft);
        await SyncBadgeAfterMutationAsync();
        NotifyDraftsUpdated();
        return expense;
    }

    public async Task DismissDraftAsync(SmsTransactionDraft draft)
    {
        await _coordinator.DismissDraftAsync(draft);
        await SyncBadgeAfterMutationAsync();
        NotifyDraftsUpdated();
    }

    public Task OpenAutostartSettingsAsync()
    {
        try
        {
            var context = Platform.AppContext;
            var intent = new Intent("miui.intent.action.OP_AUTO_START");
            intent.AddCategory(Intent.CategoryDefault);
            intent.AddFlags(ActivityFlags.NewTask);

            if (context.PackageManager?.ResolveActivity(intent, 0) != null)
            {
                context.StartActivity(intent);
                return Task.CompletedTask;
            }

            OpenAppDetailsFallback(context);
        }
        catch
        {
            OpenAppDetailsFallback(Platform.AppContext);
        }

        return Task.CompletedTask;
    }

    public Task OpenNotificationBadgeSettingsAsync()
    {
        try
        {
            var context = Platform.AppContext;
            if (OperatingSystem.IsAndroidVersionAtLeast(26))
            {
                var intent = new Intent(AndroidSettings.ActionAppNotificationSettings);
                intent.PutExtra(AndroidSettings.ExtraAppPackage, context.PackageName);
                intent.AddFlags(ActivityFlags.NewTask);
                context.StartActivity(intent);
                return Task.CompletedTask;
            }

            OpenAppDetailsFallback(context);
        }
        catch
        {
            OpenAppDetailsFallback(Platform.AppContext);
        }

        return Task.CompletedTask;
    }

    public void MarkLiveBroadcastCaptured()
    {
        _lastLiveBroadcastUtc = DateTime.UtcNow;
    }

    public void NotifyDraftsUpdated()
    {
        DraftsChanged?.Invoke(this, EventArgs.Empty);
    }

    private static void OpenAppDetailsFallback(Context context)
    {
        try
        {
            var detailsIntent = new Intent(AndroidSettings.ActionApplicationDetailsSettings);
            detailsIntent.SetData(AndroidNet.Uri.FromParts("package", context.PackageName, null));
            detailsIntent.AddFlags(ActivityFlags.NewTask);
            context.StartActivity(detailsIntent);
        }
        catch { }
    }

    private void EnsureInboxObserverRegistered()
    {
        try
        {
            if (_inboxObserver != null)
                return;

            var resolver = Platform.AppContext.ContentResolver;
            var observeUri = Telephony.Sms.ContentUri ?? Telephony.Sms.Inbox.ContentUri;
            if (resolver == null || observeUri == null)
                return;

            var handler = new Handler(Looper.MainLooper!);
            _inboxObserver = new SmsInboxContentObserver(handler, OnInboxContentChanged);
            resolver.RegisterContentObserver(observeUri, true, _inboxObserver);
            global::Android.Util.Log.Info("VyayaSms", "Registered SMS ContentObserver.");
        }
        catch (Exception ex)
        {
            global::Android.Util.Log.Warn("VyayaSms", $"Failed to register ContentObserver: {ex.Message}");
        }
    }

    private void UnregisterInboxObserver()
    {
        try
        {
            if (_inboxObserver == null)
                return;

            Platform.AppContext.ContentResolver?.UnregisterContentObserver(_inboxObserver);
            _inboxObserver.Dispose();
            _inboxObserver = null;
        }
        catch { }
    }

    private void OnInboxContentChanged()
    {
        if (!IsAutoCaptureEnabled)
            return;

        _observerDebounceCts?.Cancel();
        _observerDebounceCts?.Dispose();
        var cts = new CancellationTokenSource();
        _observerDebounceCts = cts;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(900, cts.Token);
                if (cts.IsCancellationRequested)
                    return;

                // Skip redundant inbox query if SmsBroadcastReceiver just captured the live PDU seconds ago
                if ((DateTime.UtcNow - _lastLiveBroadcastUtc).TotalSeconds < 6)
                    return;

                if (await HasPermissionAsync())
                {
                    await ScanInboxInternalAsync(daysBack: 2);
                }
            }
            catch (System.OperationCanceledException) { }
            catch (Exception ex)
            {
                global::Android.Util.Log.Warn("VyayaSms", $"Observer scan error: {ex.Message}");
            }
        });
    }

    private async Task SyncBadgeAfterMutationAsync()
    {
        var pending = await _coordinator.GetPendingDraftsAsync();
        SmsBadgeNotificationManager.SyncBadge(Platform.AppContext, pending.Count, pending.FirstOrDefault());
    }

    private static async Task RequestNotificationBadgePermissionOnceAsync()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33))
            return;

        if (Preferences.Default.Get(NotificationPromptedPrefKey, false))
            return;

        Preferences.Default.Set(NotificationPromptedPrefKey, true);
        try
        {
            var status = await Permissions.CheckStatusAsync<PostNotificationsPermission>();
            if (status != PermissionStatus.Granted)
            {
                await Permissions.RequestAsync<PostNotificationsPermission>();
            }
        }
        catch
        {
            // Optional notification badge permission must not disrupt SMS reading.
        }
    }

    private sealed class SmsInboxContentObserver : ContentObserver
    {
        private readonly Action _onChanged;

        public SmsInboxContentObserver(Handler handler, Action onChanged) : base(handler)
        {
            _onChanged = onChanged;
        }

        public override void OnChange(bool selfChange)
        {
            base.OnChange(selfChange);
            _onChanged();
        }
    }
}
