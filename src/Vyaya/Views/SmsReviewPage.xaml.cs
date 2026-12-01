using Vyaya.ViewModels;

namespace Vyaya.Views;

public partial class SmsReviewPage : ContentPage
{
    private readonly SmsReviewViewModel _viewModel;

    public SmsReviewPage(SmsReviewViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.LoadDraftsCommand.ExecuteAsync(null);
    }
}
