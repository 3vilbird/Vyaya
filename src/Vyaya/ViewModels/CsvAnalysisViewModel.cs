using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Vyaya.Controls;
using Vyaya.Models;
using Vyaya.Services;

namespace Vyaya.ViewModels;

[QueryProperty(nameof(FilePath), "filePath")]
public partial class CsvAnalysisViewModel : BaseViewModel
{
    private readonly ICsvImportService _csvImportService;

    [ObservableProperty]
    private string? _filePath;

    [ObservableProperty]
    private CsvStatementAnalysisResult? _analysisResult;

    [ObservableProperty]
    private string _statementTitle = "CSV Statement Analysis";

    [ObservableProperty]
    private string _duration = string.Empty;

    [ObservableProperty]
    private string _accountOrPhone = string.Empty;

    [ObservableProperty]
    private string _fileName = string.Empty;

    [ObservableProperty]
    private string _totalAmountFormatted = "₹0";

    [ObservableProperty]
    private int _totalExpensesCount;

    [ObservableProperty]
    private string _averageAmountFormatted = "₹0";

    [ObservableProperty]
    private bool _hasData;

    [ObservableProperty]
    private bool _isProcessingCsv;

    [ObservableProperty]
    private string _processingStatusText = "Processing statement...";

    [ObservableProperty]
    private bool _isImporting;

    [ObservableProperty]
    private bool _hasImported;

    [ObservableProperty]
    private string _importResultText = string.Empty;

    [ObservableProperty]
    private string _searchFilter = string.Empty;

    [ObservableProperty]
    private string? _selectedCategoryFilter;

    [ObservableProperty]
    private DonutChartDrawable _chartDrawable = new();

    [ObservableProperty]
    private List<ChartSegment> _currentChartSegments = new();

    [ObservableProperty]
    private List<CategoryExpenseSummary> _categoryBreakdown = new();

    [ObservableProperty]
    private List<Expense> _displayedExpenses = new();

    [ObservableProperty]
    private int _filteredTotalCount;

    [ObservableProperty]
    private bool _hasMoreTransactions;

    [ObservableProperty]
    private int _remainingTransactionsCount;

    private bool _showAllTransactions;
    private const int InitialDisplayLimit = 25;

    private List<Expense> _allStatementExpenses = new();

    public CsvAnalysisViewModel(ICsvImportService csvImportService)
    {
        _csvImportService = csvImportService;
        Title = "Statement Analysis";
    }

    async partial void OnFilePathChanged(string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            await LoadFromFilePathAsync(value);
        }
    }

    partial void OnSearchFilterChanged(string value)
    {
        ApplyExpenseFilter();
    }

    partial void OnSelectedCategoryFilterChanged(string? value)
    {
        ApplyExpenseFilter();
    }

    [RelayCommand]
    public async Task PickAndAnalyzeCsvAsync()
    {
        if (IsBusy)
            return;

        IsBusy = true;
        ClearError();

        try
        {
            var customFileType = new FilePickerFileType(
                new Dictionary<DevicePlatform, IEnumerable<string>>
                {
                    { DevicePlatform.Android, new[] { "text/csv", "text/comma-separated-values", "application/csv", "*/*" } },
                    { DevicePlatform.iOS, new[] { "public.comma-separated-values-text", "csv" } },
                    { DevicePlatform.MacCatalyst, new[] { "public.comma-separated-values-text", "csv" } },
                    { DevicePlatform.WinUI, new[] { ".csv" } }
                });

            var pickResult = await FilePicker.Default.PickAsync(new PickOptions
            {
                PickerTitle = "Select PhonePe or Vyaya CSV Statement",
                FileTypes = customFileType
            });

            if (pickResult == null)
            {
                return;
            }

            ProcessingStatusText = $"Processing {pickResult.FileName}...";
            IsProcessingCsv = true;
            await Task.Yield();

            // Copy Android content stream into memory before background processing
            using var sourceStream = await pickResult.OpenReadAsync();
            using var memoryStream = new MemoryStream();
            await sourceStream.CopyToAsync(memoryStream);
            memoryStream.Position = 0;

            var parseTask = Task.Run(() => _csvImportService.ProcessCsvStreamAsync(memoryStream, pickResult.FileName));
            var minFeedbackDelay = Task.Delay(650);
            await Task.WhenAll(parseTask, minFeedbackDelay);

            PopulateAnalysis(await parseTask);

            // Allow UI layout pass to complete behind the overlay while gears keep spinning
            await Task.Delay(120);
        }
        catch (Exception ex)
        {
            SetError($"Failed to process CSV statement: {ex.Message}");
        }
        finally
        {
            IsProcessingCsv = false;
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task LoadFromFilePathAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;

        IsBusy = true;
        ClearError();

        try
        {
            ProcessingStatusText = $"Processing {Path.GetFileName(path)}...";
            IsProcessingCsv = true;
            await Task.Yield();

            var parseTask = Task.Run(() => _csvImportService.ProcessCsvFileAsync(path));
            var minFeedbackDelay = Task.Delay(500);
            await Task.WhenAll(parseTask, minFeedbackDelay);

            PopulateAnalysis(await parseTask);
            await Task.Delay(120);
        }
        catch (Exception ex)
        {
            SetError($"Failed to read statement file: {ex.Message}");
        }
        finally
        {
            IsProcessingCsv = false;
            IsBusy = false;
        }
    }

    private void PopulateAnalysis(CsvStatementAnalysisResult analysis)
    {
        AnalysisResult = analysis;
        StatementTitle = analysis.StatementTitle;
        Duration = analysis.Duration;
        AccountOrPhone = analysis.AccountOrPhone;
        FileName = analysis.FileName;
        TotalAmountFormatted = analysis.FormattedTotalAmount;
        TotalExpensesCount = analysis.TotalExpensesCount;
        AverageAmountFormatted = analysis.FormattedAverageAmount;
        HasData = analysis.TotalExpensesCount > 0;
        HasImported = false;
        ImportResultText = string.Empty;

        // Assign collections in single batches to avoid hundreds of UI layout passes
        CategoryBreakdown = analysis.CategorySummaries.ToList();
        CurrentChartSegments = analysis.ChartSegments.ToList();

        // Populate Expenses
        _allStatementExpenses = analysis.Expenses;
        _showAllTransactions = false;
        SelectedCategoryFilter = null;
        SearchFilter = string.Empty;
        ApplyExpenseFilter();

        // Recreate Donut Chart
        ChartDrawable = new DonutChartDrawable
        {
            Segments = analysis.ChartSegments,
            TotalAmount = analysis.TotalAmount,
            CenterText = analysis.FormattedTotalAmount,
            CenterSubtext = "Statement Spend"
        };
    }

    [RelayCommand]
    public async Task ImportToLedgerAsync()
    {
        if (AnalysisResult == null || AnalysisResult.Expenses.Count == 0 || IsImporting)
            return;

        IsImporting = true;
        ProcessingStatusText = $"Importing {AnalysisResult.Expenses.Count} expenses to ledger...";
        IsProcessingCsv = true;
        ClearError();

        try
        {
            await Task.Yield();
            var expenses = AnalysisResult.Expenses;
            var importTask = Task.Run(() => _csvImportService.ImportToDatabaseAsync(expenses));
            var minDelay = Task.Delay(500);
            await Task.WhenAll(importTask, minDelay);

            var (inserted, skipped) = await importTask;

            HasImported = true;
            ImportResultText = skipped > 0
                ? $"✅ Added {inserted} new expenses to Vyaya ledger ({skipped} existing skipped)"
                : $"✅ Added all {inserted} expenses to Vyaya ledger!";

            try
            {
                HapticFeedback.Default.Perform(HapticFeedbackType.LongPress);
            }
            catch { }
        }
        catch (Exception ex)
        {
            SetError($"Failed to import expenses: {ex.Message}");
        }
        finally
        {
            IsProcessingCsv = false;
            IsImporting = false;
        }
    }

    [RelayCommand]
    public void ShowAllTransactions()
    {
        _showAllTransactions = true;
        ApplyExpenseFilter();
    }

    [RelayCommand]
    public void SelectCategoryFilter(string? categoryName)
    {
        if (SelectedCategoryFilter == categoryName)
        {
            SelectedCategoryFilter = null; // Toggle off
        }
        else
        {
            SelectedCategoryFilter = categoryName;
        }
    }

    [RelayCommand]
    public void ClearCategoryFilter()
    {
        SelectedCategoryFilter = null;
        SearchFilter = string.Empty;
    }

    private void ApplyExpenseFilter()
    {
        var query = _allStatementExpenses.AsEnumerable();

        if (!string.IsNullOrWhiteSpace(SelectedCategoryFilter))
        {
            query = query.Where(e => string.Equals(e.Category, SelectedCategoryFilter, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(SearchFilter))
        {
            var term = SearchFilter.Trim().ToLowerInvariant();
            query = query.Where(e =>
                (e.MerchantName != null && e.MerchantName.ToLowerInvariant().Contains(term)) ||
                (e.Category != null && e.Category.ToLowerInvariant().Contains(term)) ||
                (e.Note != null && e.Note.ToLowerInvariant().Contains(term)) ||
                (e.PaymentReference != null && e.PaymentReference.ToLowerInvariant().Contains(term))
            );
        }

        var matched = query.ToList();
        FilteredTotalCount = matched.Count;

        bool isFiltered = !string.IsNullOrWhiteSpace(SelectedCategoryFilter) || !string.IsNullOrWhiteSpace(SearchFilter);
        if (_showAllTransactions || isFiltered || matched.Count <= InitialDisplayLimit)
        {
            DisplayedExpenses = matched;
            HasMoreTransactions = false;
            RemainingTransactionsCount = 0;
        }
        else
        {
            DisplayedExpenses = matched.Take(InitialDisplayLimit).ToList();
            HasMoreTransactions = true;
            RemainingTransactionsCount = matched.Count - InitialDisplayLimit;
        }
    }
}
