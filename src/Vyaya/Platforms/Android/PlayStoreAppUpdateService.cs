using Android.App;
using Android.Content;
using Android.Gms.Tasks;
using Android.Runtime;
using Vyaya.Models;
using Vyaya.Services;
using Xamarin.Google.Android.Play.Core.AppUpdate;
using Xamarin.Google.Android.Play.Core.AppUpdate.Install;
using Xamarin.Google.Android.Play.Core.AppUpdate.Install.Model;
#if DEBUG
using Xamarin.Google.Android.Play.Core.AppUpdate.Testing;
#endif
using Task = System.Threading.Tasks.Task;

namespace Vyaya.Platforms.Android;

public class PlayStoreAppUpdateService : IAppUpdateService
{
    public const int InAppUpdateRequestCode = 9001;

    private readonly IAppUpdateManager _appUpdateManager;
    private readonly InstallStateListener _installStateListener;
    private AppUpdateInfo? _latestAppUpdateInfo;
    private bool _listenerRegistered;
#if DEBUG
    private FakeAppUpdateManager? _fakeUpdateManager;
    private bool _useFakeManager;
#endif

    public event EventHandler<AppUpdateInfoResult>? StatusChanged;

    public AppUpdateInfoResult CurrentStatus { get; private set; } = new()
    {
        State = AppUpdateAvailabilityState.Unknown,
        Message = "Tap to check for updates"
    };

#if DEBUG
    public bool IsDebugSimulationSupported => true;
#else
    public bool IsDebugSimulationSupported => false;
#endif

    private IAppUpdateManager ActiveManager
    {
        get
        {
#if DEBUG
            if (_useFakeManager && _fakeUpdateManager != null)
                return _fakeUpdateManager;
#endif
            return _appUpdateManager;
        }
    }

    public PlayStoreAppUpdateService()
    {
        _appUpdateManager = AppUpdateManagerFactory.Create(Platform.AppContext);
        _installStateListener = new InstallStateListener(OnInstallStateUpdated);
    }

    public async Task<AppUpdateInfoResult> CheckForUpdateAsync(bool userInitiated = false)
    {
        try
        {
            var info = await AwaitGmsTaskAsync<AppUpdateInfo>(ActiveManager.GetAppUpdateInfo());
            _latestAppUpdateInfo = info;

            var installStatus = info.InstallStatus();
            var availability = info.UpdateAvailability();

            if (installStatus == InstallStatus.Downloaded)
            {
                return UpdateStatus(new AppUpdateInfoResult
                {
                    State = AppUpdateAvailabilityState.UpdateDownloaded,
                    AvailableVersionCode = info.AvailableVersionCode(),
                    Message = "Update downloaded and ready to install."
                });
            }

            if (installStatus == InstallStatus.Downloading || installStatus == InstallStatus.Pending)
            {
                EnsureListenerRegistered();
                return UpdateStatus(new AppUpdateInfoResult
                {
                    State = AppUpdateAvailabilityState.UpdateDownloading,
                    AvailableVersionCode = info.AvailableVersionCode(),
                    Message = "Downloading update in background..."
                });
            }

            if (availability == UpdateAvailability.DeveloperTriggeredUpdateInProgress)
            {
                await ResumeImmediateUpdateIfNeededAsync(info);
                return CurrentStatus;
            }

            if (availability == UpdateAvailability.UpdateAvailable &&
                (info.IsUpdateTypeAllowed(AppUpdateType.Flexible) || info.IsUpdateTypeAllowed(AppUpdateType.Immediate)))
            {
                return UpdateStatus(new AppUpdateInfoResult
                {
                    State = AppUpdateAvailabilityState.UpdateAvailable,
                    AvailableVersionCode = info.AvailableVersionCode(),
                    Message = "A new update is available on Google Play."
                });
            }

            return UpdateStatus(new AppUpdateInfoResult
            {
                State = AppUpdateAvailabilityState.UpToDate,
                Message = "You are on the latest version."
            });
        }
        catch (Exception ex)
        {
            var raw = ex.Message ?? string.Empty;
            bool isNotPlayOwned = raw.Contains("-10", StringComparison.OrdinalIgnoreCase) ||
                                  raw.Contains("-9", StringComparison.OrdinalIgnoreCase) ||
                                  raw.Contains("not owned", StringComparison.OrdinalIgnoreCase) ||
                                  raw.Contains("Play Store", StringComparison.OrdinalIgnoreCase);

            var fallbackState = isNotPlayOwned
                ? AppUpdateAvailabilityState.NotSupported
                : AppUpdateAvailabilityState.Unknown;

            var message = fallbackState == AppUpdateAvailabilityState.NotSupported
                ? "In-app updates require installation from Google Play."
                : "Could not reach Google Play right now. Check your internet connection.";

            if (userInitiated || CurrentStatus.State == AppUpdateAvailabilityState.Unknown)
            {
                return UpdateStatus(new AppUpdateInfoResult
                {
                    State = fallbackState,
                    Message = message
                });
            }

            return CurrentStatus;
        }
    }

    public async Task<bool> StartInAppUpdateAsync(bool immediate = false)
    {
        try
        {
            var activity = Platform.CurrentActivity;
            if (activity == null)
                return false;

            if (_latestAppUpdateInfo == null)
            {
                await CheckForUpdateAsync(userInitiated: true);
            }

            var info = _latestAppUpdateInfo;
            if (info == null || info.UpdateAvailability() != UpdateAvailability.UpdateAvailable)
                return false;

            int updateType;
            if (immediate && info.IsUpdateTypeAllowed(AppUpdateType.Immediate))
            {
                updateType = AppUpdateType.Immediate;
            }
            else if (info.IsUpdateTypeAllowed(AppUpdateType.Flexible))
            {
                updateType = AppUpdateType.Flexible;
                EnsureListenerRegistered();
            }
            else if (info.IsUpdateTypeAllowed(AppUpdateType.Immediate))
            {
                updateType = AppUpdateType.Immediate;
            }
            else
            {
                return false;
            }

            var options = AppUpdateOptions.NewBuilder(updateType).Build();
#if DEBUG
            if (_useFakeManager && _fakeUpdateManager != null)
            {
                var startedFake = MainThread.IsMainThread
                    ? _fakeUpdateManager.StartUpdateFlowForResult(info, activity, options, InAppUpdateRequestCode)
                    : await MainThread.InvokeOnMainThreadAsync(() =>
                        _fakeUpdateManager.StartUpdateFlowForResult(info, activity, options, InAppUpdateRequestCode));

                if (startedFake)
                {
                    await RunFakeUpdateDialogAndDownloadAsync(info.AvailableVersionCode());
                }
                return startedFake;
            }
#endif
            return MainThread.IsMainThread
                ? ActiveManager.StartUpdateFlowForResult(info, activity, options, InAppUpdateRequestCode)
                : await MainThread.InvokeOnMainThreadAsync(() =>
                    ActiveManager.StartUpdateFlowForResult(info, activity, options, InAppUpdateRequestCode));
        }
        catch (Exception)
        {
            return false;
        }
    }

    public async Task CompleteUpdateAsync()
    {
        try
        {
            UnregisterListener();
#if DEBUG
            if (_useFakeManager && _fakeUpdateManager != null)
            {
                await AwaitGmsTaskAsync<Java.Lang.Object>(_fakeUpdateManager.CompleteUpdate());
                _fakeUpdateManager.InstallCompletes();
                _useFakeManager = false;
                _latestAppUpdateInfo = null;
                UpdateStatus(new AppUpdateInfoResult
                {
                    State = AppUpdateAvailabilityState.UpToDate,
                    Message = "Simulated update installed! You are on the latest version."
                });
                if (Shell.Current != null)
                {
                    await Shell.Current.DisplayAlertAsync(
                        "Simulated Update Installed",
                        "FakeAppUpdateManager completed the install. On a Google Play build, the app restarts into the new version.",
                        "OK");
                }
                return;
            }
#endif
            await AwaitGmsTaskAsync<Java.Lang.Object>(ActiveManager.CompleteUpdate());
        }
        catch (Exception)
        {
            // Ignore if user cancelled or Play Store already restarted the app
        }
    }

    public Task SimulateUpdateAvailableAsync()
    {
#if DEBUG
        UnregisterListener();
        _fakeUpdateManager = new FakeAppUpdateManager(Platform.AppContext);
        int currentBuild = int.TryParse(AppInfo.Current.BuildString, out var parsed) ? parsed : 1;
        _fakeUpdateManager.SetUpdateAvailable(currentBuild + 1, AppUpdateType.Flexible);
        _useFakeManager = true;
        return CheckForUpdateAsync(userInitiated: true);
#else
        return Task.CompletedTask;
#endif
    }

#if DEBUG
    private async Task RunFakeUpdateDialogAndDownloadAsync(int targetVersionCode)
    {
        if (_fakeUpdateManager == null)
            return;

        bool accepted = Shell.Current == null || await Shell.Current.DisplayAlertAsync(
            "Simulated Google Play Update",
            $"A new update for Vyaya (Build {targetVersionCode}) is ready.\n\n(Simulated locally with Google FakeAppUpdateManager)",
            "Update",
            "Not Now");

        if (!accepted)
        {
            _fakeUpdateManager.UserRejectsUpdate();
            UpdateStatus(new AppUpdateInfoResult
            {
                State = AppUpdateAvailabilityState.UpdateAvailable,
                AvailableVersionCode = targetVersionCode,
                Message = "Update cancelled. A newer version is still available."
            });
            return;
        }

        _fakeUpdateManager.UserAcceptsUpdate();
        _fakeUpdateManager.SetTotalBytesToDownload(12_000_000);
        _fakeUpdateManager.DownloadStarts();

        await Task.Delay(500);
        _fakeUpdateManager.SetBytesDownloaded(3_500_000);
        await Task.Delay(550);
        _fakeUpdateManager.SetBytesDownloaded(8_200_000);
        await Task.Delay(550);
        _fakeUpdateManager.SetBytesDownloaded(12_000_000);
        _fakeUpdateManager.DownloadCompletes();
    }
#endif

    public async Task OpenStorePageAsync()
    {
        var packageName = Platform.AppContext.PackageName ?? "com.ganapatimarathi.vyaya";
        try
        {
            var marketUri = global::Android.Net.Uri.Parse($"market://details?id={packageName}");
            var intent = new Intent(Intent.ActionView, marketUri);
            intent.AddFlags(ActivityFlags.NewTask);
            Platform.AppContext.StartActivity(intent);
        }
        catch
        {
            await Launcher.Default.OpenAsync($"https://play.google.com/store/apps/details?id={packageName}");
        }
    }

    public void OnActivityResult(int requestCode, Result resultCode)
    {
        if (requestCode != InAppUpdateRequestCode)
            return;

        if (resultCode != Result.Ok && CurrentStatus.State == AppUpdateAvailabilityState.UpdateDownloading)
        {
            UpdateStatus(new AppUpdateInfoResult
            {
                State = AppUpdateAvailabilityState.UpdateAvailable,
                AvailableVersionCode = _latestAppUpdateInfo?.AvailableVersionCode(),
                Message = "Update cancelled. A newer version is still available."
            });
        }
    }

    private async Task ResumeImmediateUpdateIfNeededAsync(AppUpdateInfo info)
    {
        try
        {
            var activity = Platform.CurrentActivity;
            if (activity == null)
                return;

            var options = AppUpdateOptions.NewBuilder(AppUpdateType.Immediate).Build();
            await MainThread.InvokeOnMainThreadAsync(() =>
                _appUpdateManager.StartUpdateFlowForResult(info, activity, options, InAppUpdateRequestCode));
        }
        catch { }
    }

    private void OnInstallStateUpdated(InstallState? state)
    {
        if (state == null)
            return;

        var status = state.InstallStatus();
        if (status == InstallStatus.Downloading || status == InstallStatus.Pending)
        {
            UpdateStatus(new AppUpdateInfoResult
            {
                State = AppUpdateAvailabilityState.UpdateDownloading,
                AvailableVersionCode = _latestAppUpdateInfo?.AvailableVersionCode(),
                BytesDownloaded = state.BytesDownloaded(),
                TotalBytesToDownload = state.TotalBytesToDownload(),
                Message = "Downloading update..."
            });
        }
        else if (status == InstallStatus.Downloaded)
        {
            UnregisterListener();
            UpdateStatus(new AppUpdateInfoResult
            {
                State = AppUpdateAvailabilityState.UpdateDownloaded,
                AvailableVersionCode = _latestAppUpdateInfo?.AvailableVersionCode(),
                Message = "Update downloaded and ready to install."
            });
        }
        else if (status == InstallStatus.Installed)
        {
            UnregisterListener();
            UpdateStatus(new AppUpdateInfoResult
            {
                State = AppUpdateAvailabilityState.UpToDate,
                Message = "You are on the latest version."
            });
        }
        else if (status == InstallStatus.Failed || status == InstallStatus.Canceled)
        {
            UnregisterListener();
            UpdateStatus(new AppUpdateInfoResult
            {
                State = AppUpdateAvailabilityState.UpdateAvailable,
                AvailableVersionCode = _latestAppUpdateInfo?.AvailableVersionCode(),
                Message = status == InstallStatus.Canceled
                    ? "Update download was cancelled."
                    : "Update download failed. Please try again."
            });
        }
    }

    private void EnsureListenerRegistered()
    {
        if (_listenerRegistered)
            return;
        ActiveManager.RegisterListener(_installStateListener);
        _listenerRegistered = true;
    }

    private void UnregisterListener()
    {
        if (!_listenerRegistered)
            return;
        try
        {
            ActiveManager.UnregisterListener(_installStateListener);
        }
        catch { }
        _listenerRegistered = false;
    }

    private AppUpdateInfoResult UpdateStatus(AppUpdateInfoResult result)
    {
        CurrentStatus = result;
        StatusChanged?.Invoke(this, result);
        return result;
    }

    private static Task<TResult> AwaitGmsTaskAsync<TResult>(global::Android.Gms.Tasks.Task gmsTask)
        where TResult : class, IJavaObject
    {
        var tcs = new TaskCompletionSource<TResult>();
        var listener = new GmsTaskListener<TResult>(tcs);
        gmsTask.AddOnSuccessListener(listener);
        gmsTask.AddOnFailureListener(listener);
        return tcs.Task;
    }

    private sealed class GmsTaskListener<TResult> : Java.Lang.Object, IOnSuccessListener, IOnFailureListener
        where TResult : class, IJavaObject
    {
        private readonly TaskCompletionSource<TResult> _tcs;

        public GmsTaskListener(TaskCompletionSource<TResult> tcs)
        {
            _tcs = tcs;
        }

        public void OnSuccess(Java.Lang.Object? result)
        {
            if (result == null)
            {
                _tcs.TrySetResult(null!);
                return;
            }

            if (result is TResult typed)
            {
                _tcs.TrySetResult(typed);
            }
            else
            {
                var cast = result.JavaCast<TResult>();
                _tcs.TrySetResult(cast);
            }
        }

        public void OnFailure(Java.Lang.Exception e)
        {
            _tcs.TrySetException(e);
        }
    }

    private sealed class InstallStateListener : Java.Lang.Object, IInstallStateUpdatedListener
    {
        private readonly Action<InstallState?> _onStateUpdate;

        public InstallStateListener(Action<InstallState?> onStateUpdate)
        {
            _onStateUpdate = onStateUpdate;
        }

        public void OnStateUpdate(InstallState? state)
        {
            _onStateUpdate(state);
        }
    }
}
