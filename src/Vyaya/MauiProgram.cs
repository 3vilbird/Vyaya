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

        // Domain Services
        builder.Services.AddSingleton<ICategoryService, CategoryService>();
        builder.Services.AddSingleton<IExpenseService, ExpenseService>();
        builder.Services.AddSingleton<IExpenseReportService, ExpenseReportService>();
        builder.Services.AddSingleton<IExportService, ExportService>();
        builder.Services.AddSingleton<ICsvImportService, CsvImportService>();

#if ANDROID
        builder.Services.AddSingleton<IAppUpdateService, Platforms.Android.PlayStoreAppUpdateService>();
#else
        builder.Services.AddSingleton<IAppUpdateService, DefaultAppUpdateService>();
#endif

        // ViewModels
        builder.Services.AddTransient<HomeViewModel>();
        builder.Services.AddTransient<AddExpenseViewModel>();
        builder.Services.AddTransient<ExpensesViewModel>();
        builder.Services.AddTransient<ExpenseDetailViewModel>();
        builder.Services.AddTransient<MonthlySummaryViewModel>();
        builder.Services.AddTransient<SettingsViewModel>();
        builder.Services.AddTransient<CsvAnalysisViewModel>();

        // Views
        builder.Services.AddTransient<HomePage>();
        builder.Services.AddTransient<AddExpensePage>();
        builder.Services.AddTransient<ExpensesPage>();
        builder.Services.AddTransient<ExpenseDetailPage>();
        builder.Services.AddTransient<MonthlySummaryPage>();
        builder.Services.AddTransient<SettingsPage>();
        builder.Services.AddTransient<CsvAnalysisPage>();

        return builder.Build();
    }
}
