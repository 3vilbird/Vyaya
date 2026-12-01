using Vyaya.Models;

namespace Vyaya.Services;

public interface IAppUpdateService
{
    event EventHandler<AppUpdateInfoResult>? StatusChanged;

    AppUpdateInfoResult CurrentStatus { get; }

    Task<AppUpdateInfoResult> CheckForUpdateAsync(bool userInitiated = false);

    Task<bool> StartInAppUpdateAsync(bool immediate = false);

    Task CompleteUpdateAsync();

    Task OpenStorePageAsync();
}
