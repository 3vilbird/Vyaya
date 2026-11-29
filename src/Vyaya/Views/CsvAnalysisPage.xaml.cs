using Vyaya.ViewModels;

namespace Vyaya.Views;

public partial class CsvAnalysisPage : ContentPage
{
    private readonly CsvAnalysisViewModel _viewModel;

    public CsvAnalysisPage(CsvAnalysisViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();

        // If no data loaded yet, automatically trigger the file picker prompt
        if (!_viewModel.HasData && string.IsNullOrEmpty(_viewModel.FilePath))
        {
            await _viewModel.PickAndAnalyzeCsvCommand.ExecuteAsync(null);
        }
    }
}
