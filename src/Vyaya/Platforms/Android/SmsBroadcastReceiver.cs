using System.Text;
using Android.App;
using Android.Content;
using Android.Provider;
using Vyaya.Data;
using Vyaya.Models;
using Vyaya.Services;

namespace Vyaya.Platforms.Android;

[BroadcastReceiver(Enabled = true, Exported = true, Permission = "android.permission.BROADCAST_SMS")]
[IntentFilter(new[] { Telephony.Sms.Intents.SmsReceivedAction }, Priority = 999)]
public class SmsBroadcastReceiver : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context == null || intent?.Action != Telephony.Sms.Intents.SmsReceivedAction)
            return;

        if (!Preferences.Default.Get(AndroidSmsReaderService.AutoCapturePrefKey, true))
            return;

        var messages = Telephony.Sms.Intents.GetMessagesFromIntent(intent);
        if (messages == null || messages.Length == 0)
            return;

        // Reconstruct multi-part SMS grouped by originating sender
        var grouped = new Dictionary<string, (StringBuilder Body, long TimestampMillis)>(StringComparer.Ordinal);
        foreach (var msg in messages)
        {
            if (msg == null)
                continue;

            var sender = msg.DisplayOriginatingAddress ?? msg.OriginatingAddress ?? string.Empty;
            var part = msg.DisplayMessageBody ?? msg.MessageBody ?? string.Empty;
            long ts = msg.TimestampMillis > 0 ? msg.TimestampMillis : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

            if (!grouped.TryGetValue(sender, out var entry))
            {
                entry = (new StringBuilder(), ts);
                grouped[sender] = entry;
            }
            entry.Body.Append(part);
        }

        if (grouped.Count == 0)
            return;

        var pendingResult = GoAsync();
        _ = Task.Run(async () =>
        {
            try
            {
                var services = IPlatformApplication.Current?.Services;
                var parser = services?.GetService<IBankSmsParser>() ?? new BankSmsParser();

                SmsReviewCoordinator coordinator;
                if (services?.GetService<SmsReviewCoordinator>() is { } diCoordinator)
                {
                    coordinator = diCoordinator;
                }
                else
                {
                    var db = new AppDatabase();
                    coordinator = new SmsReviewCoordinator(
                        new SmsDraftRepository(db),
                        new ExpenseRepository(db),
                        new CategoryRepository(db));
                }

                var categoryMeta = await coordinator.GetCategoryMapAsync();
                var parsedDrafts = new List<SmsTransactionDraft>();

                foreach (var (sender, (bodyBuilder, tsMillis)) in grouped)
                {
                    var receivedUtc = DateTimeOffset.FromUnixTimeMilliseconds(tsMillis).UtcDateTime;
                    var draft = parser.TryParseDebitSms(sender, bodyBuilder.ToString(), receivedUtc, categoryMeta);
                    if (draft != null)
                    {
                        parsedDrafts.Add(draft);
                    }
                }

                if (parsedDrafts.Count > 0)
                {
                    var smsReaderService = services?.GetService<ISmsReaderService>();
                    smsReaderService?.MarkLiveBroadcastCaptured();

                    int added = await coordinator.SaveParsedDraftsAsync(parsedDrafts);
                    global::Android.Util.Log.Info("VyayaSms", $"SmsBroadcastReceiver parsed {parsedDrafts.Count} draft(s), added {added}.");
                    if (added > 0)
                    {
                        int totalPending = await coordinator.GetPendingCountAsync();
                        SmsBadgeNotificationManager.SyncBadge(context, totalPending, parsedDrafts[0]);
                        smsReaderService?.NotifyDraftsUpdated();
                    }
                }
            }
            catch (Exception ex)
            {
                global::Android.Util.Log.Warn("VyayaSms", $"SmsBroadcastReceiver error: {ex.Message}");
            }
            finally
            {
                pendingResult?.Finish();
            }
        });
    }
}
