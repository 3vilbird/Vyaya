using System.Windows.Input;

namespace Vyaya.Controls;

public partial class PendingSmsFloatingBadge : ContentView
{
    public static readonly BindableProperty PendingCountProperty = BindableProperty.Create(
        nameof(PendingCount),
        typeof(int),
        typeof(PendingSmsFloatingBadge),
        0,
        propertyChanged: OnPendingCountChanged);

    public static readonly BindableProperty TapCommandProperty = BindableProperty.Create(
        nameof(TapCommand),
        typeof(ICommand),
        typeof(PendingSmsFloatingBadge));

    public int PendingCount
    {
        get => (int)GetValue(PendingCountProperty);
        set => SetValue(PendingCountProperty, value);
    }

    public ICommand? TapCommand
    {
        get => (ICommand?)GetValue(TapCommandProperty);
        set => SetValue(TapCommandProperty, value);
    }

    public PendingSmsFloatingBadge()
    {
        InitializeComponent();
        UpdateVisualState(0);
    }

    private static void OnPendingCountChanged(BindableObject bindable, object oldValue, object newValue)
    {
        if (bindable is PendingSmsFloatingBadge control && newValue is int count)
        {
            control.UpdateVisualState(count);
        }
    }

    private void UpdateVisualState(int count)
    {
        IsVisible = count > 0;
        CountLabel.Text = count > 99 ? "99+" : Math.Max(0, count).ToString();
    }

    private void OnBadgeTapped(object? sender, TappedEventArgs e)
    {
        if (TapCommand?.CanExecute(null) == true)
        {
            TapCommand.Execute(null);
        }
    }
}
