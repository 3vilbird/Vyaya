using Vyaya.ViewModels;

namespace Vyaya.Views;

public partial class CsvAnalysisPage : ContentPage
{
    private readonly CsvAnalysisViewModel _viewModel;
    private bool _hasPromptedPicker;

    public CsvAnalysisPage(CsvAnalysisViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();

        // Trigger the file picker once on initial visit if no data is loaded yet
        if (!_hasPromptedPicker && !_viewModel.HasData && string.IsNullOrEmpty(_viewModel.FilePath))
        {
            _hasPromptedPicker = true;
            await _viewModel.PickAndAnalyzeCsvCommand.ExecuteAsync(null);
        }
    }
}
