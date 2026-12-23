using Microsoft.Extensions.Logging;
using Vyaya.Data;
using Vyaya.Services;
using Vyaya.ViewModels;
using Vyaya.Views;

namespace Vyaya;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<App>()
            .ConfigureFonts(fonts =>
            {
                fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
                fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
            });

#if DEBUG
        builder.Logging.AddDebug();
#endif

        // Database & Repositories
        builder.Services.AddSingleton<AppDatabase>();
        builder.Services.AddSingleton<ICategoryRepository, CategoryRepository>();
        builder.Services.AddSingleton<IExpenseRepository, ExpenseRepository>();
        builder.Services.AddSingleton<ISmsDraftRepository, SmsDraftRepository>();
        builder.Services.AddSingleton<IPriceTrackingRepository, PriceTrackingRepository>();

        // Domain Services
        builder.Services.AddSingleton<ICategoryService, CategoryService>();
        builder.Services.AddSingleton<IExpenseService, ExpenseService>();
        builder.Services.AddSingleton<IExpenseReportService, ExpenseReportService>();
        builder.Services.AddSingleton<IExportService, ExportService>();
        builder.Services.AddSingleton<ICsvImportService, CsvImportService>();
        builder.Services.AddSingleton<IBankSmsParser, BankSmsParser>();
        builder.Services.AddSingleton<IPriceTrackingService, PriceTrackingService>();
        builder.Services.AddSingleton<SmsReviewCoordinator>();

#if ANDROID
        builder.Services.AddSingleton<IAppUpdateService, Platforms.Android.PlayStoreAppUpdateService>();
        builder.Services.AddSingleton<ISmsReaderService, Platforms.Android.AndroidSmsReaderService>();
#else
        builder.Services.AddSingleton<IAppUpdateService, DefaultAppUpdateService>();
        builder.Services.AddSingleton<ISmsReaderService, DefaultSmsReaderService>();
#endif

        // ViewModels
        builder.Services.AddTransient<HomeViewModel>();
        builder.Services.AddTransient<AddExpenseViewModel>();
        builder.Services.AddTransient<ExpensesViewModel>();
        builder.Services.AddTransient<ExpenseDetailViewModel>();
        builder.Services.AddTransient<MonthlySummaryViewModel>();
        builder.Services.AddTransient<SettingsViewModel>();
        builder.Services.AddTransient<CsvAnalysisViewModel>();
        builder.Services.AddTransient<SmsReviewViewModel>();

        // Views
        builder.Services.AddTransient<HomePage>();
        builder.Services.AddTransient<AddExpensePage>();
        builder.Services.AddTransient<ExpensesPage>();
        builder.Services.AddTransient<ExpenseDetailPage>();
        builder.Services.AddTransient<MonthlySummaryPage>();
        builder.Services.AddTransient<SettingsPage>();
        builder.Services.AddTransient<CsvAnalysisPage>();
        builder.Services.AddTransient<SmsReviewPage>();

        return builder.Build();
    }
}
