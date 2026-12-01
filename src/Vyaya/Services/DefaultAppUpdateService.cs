using Vyaya.Models;

namespace Vyaya.Services;

public class DefaultAppUpdateService : IAppUpdateService
{
    public event EventHandler<AppUpdateInfoResult>? StatusChanged;

    public AppUpdateInfoResult CurrentStatus { get; private set; } = new()
    {
        State = AppUpdateAvailabilityState.NotSupported,
        Message = "In-app updates are supported on Google Play Android builds."
    };

    public bool IsDebugSimulationSupported => false;

    public Task<AppUpdateInfoResult> CheckForUpdateAsync(bool userInitiated = false)
    {
        StatusChanged?.Invoke(this, CurrentStatus);
        return Task.FromResult(CurrentStatus);
    }

    public Task<bool> StartInAppUpdateAsync(bool immediate = false) => Task.FromResult(false);

    public Task CompleteUpdateAsync() => Task.CompletedTask;

    public Task SimulateUpdateAvailableAsync() => Task.CompletedTask;

    public async Task OpenStorePageAsync()
    {
        try
        {
            await Launcher.Default.OpenAsync("https://play.google.com/store/apps/details?id=com.ganapatimarathi.vyaya");
        }
        catch { }
    }
}
