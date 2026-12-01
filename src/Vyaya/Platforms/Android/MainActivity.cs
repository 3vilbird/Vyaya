using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Vyaya.Platforms.Android;
using Vyaya.Services;

namespace Vyaya;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop, ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
    private bool _pendingOpenSmsReview;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        CaptureNavigationIntent(Intent);
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        Intent = intent;
        CaptureNavigationIntent(intent);
        _ = DispatchPendingNavigationAsync();
    }

    protected override async void OnResume()
    {
        base.OnResume();

        await DispatchPendingNavigationAsync();
        await SyncPendingSmsStateOnResumeAsync();

        var updateService = IPlatformApplication.Current?.Services.GetService<IAppUpdateService>();
        if (updateService is PlayStoreAppUpdateService)
        {
            await updateService.CheckForUpdateAsync(userInitiated: false);
        }
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);

        var updateService = IPlatformApplication.Current?.Services.GetService<IAppUpdateService>();
        if (updateService is PlayStoreAppUpdateService playUpdateService)
        {
            playUpdateService.OnActivityResult(requestCode, resultCode);
        }
    }

    private void CaptureNavigationIntent(Intent? intent)
    {
        var target = intent?.GetStringExtra(SmsBadgeNotificationManager.NavigateToExtraKey);
        if (string.Equals(target, SmsBadgeNotificationManager.NavigateToSmsReviewValue, StringComparison.Ordinal))
        {
            _pendingOpenSmsReview = true;
            intent?.RemoveExtra(SmsBadgeNotificationManager.NavigateToExtraKey);
        }
    }

    private async Task DispatchPendingNavigationAsync()
    {
        if (!_pendingOpenSmsReview)
            return;

        // Wait briefly for Shell to mount on cold launch from notification tap
        for (int attempt = 0; attempt < 20 && Shell.Current == null; attempt++)
        {
            await Task.Delay(50);
        }

        if (Shell.Current != null)
        {
            _pendingOpenSmsReview = false;
            var currentRoute = Shell.Current.CurrentState?.Location?.OriginalString ?? string.Empty;
            if (!currentRoute.Contains(SmsBadgeNotificationManager.NavigateToSmsReviewValue, StringComparison.OrdinalIgnoreCase))
            {
                await MainThread.InvokeOnMainThreadAsync(async () =>
                {
                    await Shell.Current.GoToAsync(SmsBadgeNotificationManager.NavigateToSmsReviewValue);
                });
            }
        }
    }

    private async Task SyncPendingSmsStateOnResumeAsync()
    {
        try
        {
            var smsService = IPlatformApplication.Current?.Services.GetService<ISmsReaderService>();
            if (smsService == null)
                return;

            await smsService.SyncAutoCaptureAsync();
        }
        catch { }
    }
}
