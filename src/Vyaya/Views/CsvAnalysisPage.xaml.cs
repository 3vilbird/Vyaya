using System.ComponentModel;
using Vyaya.ViewModels;

namespace Vyaya.Views;

public partial class CsvAnalysisPage : ContentPage
{
    private readonly CsvAnalysisViewModel _viewModel;
    private bool _hasPromptedPicker;
    private IDispatcherTimer? _gearTimer;

    public CsvAnalysisPage(CsvAnalysisViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;

        if (_viewModel.IsProcessingCsv)
        {
            StartGearAnimation();
        }

        // Trigger the file picker once on initial visit if no data is loaded yet
        if (!_hasPromptedPicker && !_viewModel.HasData && string.IsNullOrEmpty(_viewModel.FilePath))
        {
            _hasPromptedPicker = true;
            await _viewModel.PickAndAnalyzeCsvCommand.ExecuteAsync(null);
        }
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        StopGearAnimation();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CsvAnalysisViewModel.IsProcessingCsv))
        {
            if (MainThread.IsMainThread)
            {
                if (_viewModel.IsProcessingCsv)
                    StartGearAnimation();
                else
                    StopGearAnimation();
            }
            else
            {
                MainThread.BeginInvokeOnMainThread(() =>
                {
                    if (_viewModel.IsProcessingCsv)
                        StartGearAnimation();
                    else
                        StopGearAnimation();
                });
            }
        }
    }

    private void StartGearAnimation()
    {
        if (_gearTimer != null && _gearTimer.IsRunning)
            return;

        _gearTimer = Dispatcher.CreateTimer();
        _gearTimer.Interval = TimeSpan.FromMilliseconds(16);
        _gearTimer.Tick += OnGearTimerTick;
        _gearTimer.Start();
    }

    private void OnGearTimerTick(object? sender, EventArgs e)
    {
        if (!_viewModel.IsProcessingCsv)
        {
            StopGearAnimation();
            return;
        }

        PrimaryGearIcon.Rotation = (PrimaryGearIcon.Rotation + 4.5) % 360;
        SecondaryGearIcon.Rotation = (SecondaryGearIcon.Rotation - 6.0 + 360) % 360;
    }

    private void StopGearAnimation()
    {
        if (_gearTimer != null)
        {
            _gearTimer.Stop();
            _gearTimer.Tick -= OnGearTimerTick;
            _gearTimer = null;
        }

        PrimaryGearIcon.Rotation = 0;
        SecondaryGearIcon.Rotation = 0;
    }
}
