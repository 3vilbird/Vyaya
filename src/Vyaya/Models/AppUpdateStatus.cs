namespace Vyaya.Models;

public enum AppUpdateAvailabilityState
{
    Unknown,
    UpToDate,
    UpdateAvailable,
    UpdateDownloading,
    UpdateDownloaded,
    NotSupported
}

public class AppUpdateInfoResult
{
    public AppUpdateAvailabilityState State { get; set; } = AppUpdateAvailabilityState.Unknown;
    public int? AvailableVersionCode { get; set; }
    public long BytesDownloaded { get; set; }
    public long TotalBytesToDownload { get; set; }
    public string Message { get; set; } = string.Empty;

    public bool IsUpdateAvailable => State == AppUpdateAvailabilityState.UpdateAvailable;
    public bool IsDownloading => State == AppUpdateAvailabilityState.UpdateDownloading;
    public bool IsDownloaded => State == AppUpdateAvailabilityState.UpdateDownloaded;

    public int ProgressPercentage => TotalBytesToDownload > 0
        ? (int)Math.Clamp(BytesDownloaded * 100 / TotalBytesToDownload, 0, 100)
        : 0;
}
