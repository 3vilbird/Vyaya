using Vyaya.Models;

namespace Vyaya.Services;

public interface ILocalWebServerService
{
    event EventHandler<LocalWebServerStatus>? StatusChanged;
    event EventHandler? DataChanged;

    LocalWebServerStatus CurrentStatus { get; }

    bool IsRunning { get; }

    Task<LocalWebServerStatus> StartAsync(int port = 8080);

    Task StopAsync();

    void NotifyDataChanged();
}
