using System.Globalization;

namespace Vyaya.Models;

public class CsvStatementAnalysisResult
{
    public string FileName { get; set; } = string.Empty;
    public string StatementTitle { get; set; } = "Statement Analysis";
    public string AccountOrPhone { get; set; } = string.Empty;
    public string Duration { get; set; } = string.Empty;
    public int TotalRecords { get; set; }
    public int TotalExpensesCount { get; set; }
    public decimal TotalAmount { get; set; }
    public decimal AverageAmount { get; set; }

    public List<Expense> Expenses { get; set; } = new();
    public List<CategoryExpenseSummary> CategorySummaries { get; set; } = new();
    public List<ChartSegment> ChartSegments { get; set; } = new();

    public string FormattedTotalAmount
    {
        get
        {
            var culture = new CultureInfo("en-IN");
            return TotalAmount % 1 == 0
                ? $"₹{TotalAmount.ToString("N0", culture)}"
                : $"₹{TotalAmount.ToString("N2", culture)}";
        }
    }

    public string FormattedAverageAmount
    {
        get
        {
            var culture = new CultureInfo("en-IN");
            return $"₹{AverageAmount.ToString("N2", culture)}";
        }
    }
}
