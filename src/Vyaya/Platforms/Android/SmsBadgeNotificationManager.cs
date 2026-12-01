using Android;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using AndroidX.Core.App;
using AndroidX.Core.Content;
using Java.Lang.Reflect;
using Vyaya.Models;

namespace Vyaya.Platforms.Android;

/// <summary>
/// Keeps an Android notification badge (launcher unread dot/count + alert) synchronized
/// with pending SMS expenses awaiting user review. Completely offline and local.
/// </summary>
public static class SmsBadgeNotificationManager
{
    public const string ChannelId = "vyaya_sms_review";
    public const string ChannelName = "Bank SMS Review Alerts";
    public const int NotificationId = 9101;
    public const string NavigateToExtraKey = "navigate_to";
    public const string NavigateToSmsReviewValue = "smsReview";

    private static int _lastSyncedCount = -1;

    public static void EnsureChannel(Context context)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(26))
            return;

        if (context.GetSystemService(Context.NotificationService) is not NotificationManager manager)
            return;

        if (manager.GetNotificationChannel(ChannelId) != null)
            return;

        var channel = new NotificationChannel(ChannelId, ChannelName, NotificationImportance.Default)
        {
            Description = "Shows an unread badge on Vyaya when bank deduction SMS expenses wait for your review."
        };
        channel.SetShowBadge(true);
        manager.CreateNotificationChannel(channel);
    }

    public static bool HasNotificationPermission(Context context)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33))
            return true;

        return ContextCompat.CheckSelfPermission(context, Manifest.Permission.PostNotifications) == Permission.Granted;
    }

    public static void SyncBadge(Context context, int pendingCount, SmsTransactionDraft? latestDraft = null)
    {
        try
        {
            var manager = NotificationManagerCompat.From(context);
            if (manager == null)
                return;

            if (pendingCount <= 0)
            {
                _lastSyncedCount = 0;
                manager.Cancel(NotificationId);
                return;
            }

            if (!HasNotificationPermission(context))
                return;

            // Skip redundant notify calls only when our notification is STILL active with the same count
            if (_lastSyncedCount == pendingCount && IsNotificationCurrentlyActive(context))
                return;

            EnsureChannel(context);

            var launchIntent = new Intent(context, typeof(MainActivity));
            launchIntent.SetFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
            launchIntent.PutExtra(NavigateToExtraKey, NavigateToSmsReviewValue);

            var pendingFlags = PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable;
            var contentIntent = PendingIntent.GetActivity(context, NotificationId, launchIntent, pendingFlags);

            string title = pendingCount == 1
                ? "1 bank expense to review"
                : $"{pendingCount} bank expenses to review";

            string body = latestDraft != null
                ? $"{latestDraft.DisplayTitle} • {latestDraft.FormattedAmount} — Tap to review & add to ledger"
                : "Tap to review & add pending SMS deductions to your ledger";

            int smallIcon = global::Vyaya.Resource.Drawable.ic_stat_sms_review;

            var builder = new NotificationCompat.Builder(context, ChannelId);
            builder.SetSmallIcon(smallIcon);
            builder.SetColor(global::Android.Graphics.Color.ParseColor("#FF453A"));
            builder.SetContentTitle(title);
            builder.SetContentText(body);
            builder.SetNumber(pendingCount);
            builder.SetBadgeIconType(NotificationCompat.BadgeIconSmall);
            builder.SetOnlyAlertOnce(true);
            builder.SetAutoCancel(false);
            builder.SetPriority(NotificationCompat.PriorityDefault);
            builder.SetCategory(NotificationCompat.CategoryMessage);

            if (contentIntent != null)
            {
                builder.SetContentIntent(contentIntent);
            }

            var notification = builder.Build();
            if (notification != null)
            {
                ApplyXiaomiMiuiBadgeCount(notification, pendingCount);
                _lastSyncedCount = pendingCount;
                manager.Notify(NotificationId, notification);
            }
        }
        catch (Exception ex)
        {
            global::Android.Util.Log.Warn("VyayaSms", $"SyncBadge failed: {ex.Message}");
        }
    }

    private static bool IsNotificationCurrentlyActive(Context context)
    {
        try
        {
            if (context.GetSystemService(Context.NotificationService) is NotificationManager nm)
            {
                var active = nm.GetActiveNotifications();
                if (active != null)
                {
                    foreach (var sbn in active)
                    {
                        if (sbn.Id == NotificationId)
                            return true;
                    }
                }
            }
        }
        catch { }

        return false;
    }

    private static void ApplyXiaomiMiuiBadgeCount(global::Android.App.Notification notification, int pendingCount)
    {
        try
        {
            Field? field = null;
            try
            {
                field = notification.Class.GetField("extraNotification");
            }
            catch
            {
                field = notification.Class.GetDeclaredField("extraNotification");
            }

            if (field == null)
                return;

            field.Accessible = true;
            var extraNotification = field.Get(notification);
            if (extraNotification == null)
                return;

            var intType = Java.Lang.Integer.Type;
            if (intType == null)
                return;

            var setMessageCount = extraNotification.Class.GetDeclaredMethod("setMessageCount", intType);
            setMessageCount.Accessible = true;
            setMessageCount.Invoke(extraNotification, Java.Lang.Integer.ValueOf(pendingCount));
        }
        catch
        {
            // Expected on non-Xiaomi devices; standard Android SetNumber applies instead.
        }
    }
}
