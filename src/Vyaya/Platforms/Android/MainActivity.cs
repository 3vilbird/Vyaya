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
    protected override async void OnResume()
    {
        base.OnResume();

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
}
