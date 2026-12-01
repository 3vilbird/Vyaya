namespace Vyaya.Services;

/// <summary>
/// Shared helper that keeps a ViewModel's pending SMS count synchronized with
/// <see cref="ISmsReaderService"/> across inbox scans, background broadcasts, and reviews.
/// </summary>
public sealed class SmsPendingBadgeWatcher
{
    private readonly ISmsReaderService _smsReaderService;
    private readonly Action<int> _onCountChanged;

    public SmsPendingBadgeWatcher(ISmsReaderService smsReaderService, Action<int> onCountChanged)
    {
        _smsReaderService = smsReaderService;
        _onCountChanged = onCountChanged;
        _smsReaderService.DraftsChanged += OnDraftsChanged;
    }

    public async Task RefreshAsync()
    {
        try
        {
            int count = await _smsReaderService.GetPendingCountAsync();
            DispatchToMainThread(() => _onCountChanged(count));
        }
        catch
        {
            // Badge refresh failures must never break host ViewModel loading.
        }
    }

    private void OnDraftsChanged(object? sender, EventArgs e)
    {
        _ = RefreshAsync();
    }

    private static void DispatchToMainThread(Action action)
    {
        try
        {
            if (MainThread.IsMainThread)
                action();
            else
                MainThread.BeginInvokeOnMainThread(action);
        }
        catch
        {
            action();
        }
    }
}
