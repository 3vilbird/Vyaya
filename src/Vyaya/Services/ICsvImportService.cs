using Vyaya.Models;

namespace Vyaya.Services;

public interface ICsvImportService
{
    Task<CsvStatementAnalysisResult> ProcessCsvStreamAsync(Stream stream, string fileName = "statement.csv");
    Task<CsvStatementAnalysisResult> ProcessCsvFileAsync(string filePath);
    Task<(int inserted, int skipped)> ImportToDatabaseAsync(List<Expense> expenses);
}
