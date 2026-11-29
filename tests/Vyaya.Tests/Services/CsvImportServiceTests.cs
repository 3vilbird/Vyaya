using System.Text;
using Vyaya.Data;
using Vyaya.Models;
using Vyaya.Services;
using Xunit;

namespace Vyaya.Tests.Services;

public class CsvImportServiceTests
{
    private readonly MockExpenseRepository _expenseRepo = new();
    private readonly MockCategoryRepository _catRepo = new();
    private readonly CsvImportService _importService;

    public CsvImportServiceTests()
    {
        _importService = new CsvImportService(_expenseRepo, _catRepo);
    }

    [Fact]
    public async Task ProcessCsvFileAsync_WithSamplePhonePeCsv_ParsesAll105TransactionsAccurately()
    {
        string samplePath = "/home/ganaa/Downloads/PhonePe_Statement_Oct2026_Nov2026 - PhonePe_Statement_Oct2026_Nov2026.csv";
        if (!File.Exists(samplePath))
            return; // Skip if file not available in environment

        var result = await _importService.ProcessCsvFileAsync(samplePath);

        Assert.NotNull(result);
        Assert.Equal("PhonePe Statement", result.StatementTitle);
        Assert.Equal("8762377825", result.AccountOrPhone);
        Assert.Equal("21 Oct, 2026 - 20 Nov, 2026", result.Duration);
        Assert.Equal(105, result.TotalExpensesCount);
        Assert.Equal(71935.56m, result.TotalAmount);
        Assert.True(result.AverageAmount > 0);

        // Verify categories exist and percentages sum to ~100%
        Assert.NotEmpty(result.CategorySummaries);
        var totalPct = result.CategorySummaries.Sum(c => c.Percentage);
        Assert.InRange(totalPct, 99.0, 101.0);

        // Verify chart segments
        Assert.NotEmpty(result.ChartSegments);
        Assert.Equal(result.CategorySummaries.Count, result.ChartSegments.Count);

        // Verify sample merchant parsing
        var first = result.Expenses[0];
        Assert.Equal("ROSHAN", first.MerchantName);
        Assert.Equal(100m, first.Amount);
        Assert.Equal(ExpenseStatus.Paid, first.Status);
        Assert.Equal(PaymentMethod.Upi, first.PaymentMethod);
        Assert.Equal("T2611201920307648796771", first.PaymentReference);
    }

    [Fact]
    public async Task ProcessCsvStreamAsync_WithPhonePeCsvStream_CalculatesCorrectCategoriesAndPieChart()
    {
        var csv = @"Transaction Statement for 9876543210,,,,,,,,,
Duration,""01 Nov, 2026 - 15 Nov, 2026"",,,,,,,,,
,,,,,,,,,
Date,Time,Transaction Details,Transaction ID,UTR,Transaction Type,Credit/debit instrument,Amount,,,,
""Nov 15, 2026"",10:30 AM,Paid to Smart Point Bangalore U066,T1001,UTR1,DEBIT,Paid by XXXX1234,500,,,,
""Nov 14, 2026"",01:15 PM,Paid to Indian Railways,T1002,UTR2,DEBIT,Paid by XXXX1234,350,,,,
""Nov 13, 2026"",08:00 PM,Paid to APOLLO PHARMACY,T1003,UTR3,DEBIT,Paid by XXXX1234,650,,,,
""Nov 12, 2026"",07:30 PM,Paid to District Movies,T1004,UTR4,DEBIT,Paid by XXXX1234,400,,,,
""Nov 11, 2026"",02:00 PM,Paid to Amazon India,T1005,UTR5,DEBIT,Paid by XXXX1234,1200,,,,
""Nov 10, 2026"",11:00 AM,Paid to Divine dosa areai,T1006,UTR6,DEBIT,Paid by XXXX1234,100,,,,
""Nov 09, 2026"",09:00 AM,Received from Friend,T1007,UTR7,CREDIT,Paid to XXXX1234,2000,,,,";

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));
        var result = await _importService.ProcessCsvStreamAsync(stream, "statement_test.csv");

        Assert.Equal("PhonePe Statement", result.StatementTitle);
        Assert.Equal("9876543210", result.AccountOrPhone);
        Assert.Equal("01 Nov, 2026 - 15 Nov, 2026", result.Duration);
        
        // 6 DEBITs, 1 CREDIT ignored
        Assert.Equal(6, result.TotalExpensesCount);
        Assert.Equal(3200m, result.TotalAmount); // 500+350+650+400+1200+100 = 3200

        // Verify Auto-Categorization
        var grocery = result.Expenses.First(e => e.PaymentReference == "T1001");
        Assert.Equal("Groceries", grocery.Category);

        var travel = result.Expenses.First(e => e.PaymentReference == "T1002");
        Assert.Equal("Travel", travel.Category);

        var health = result.Expenses.First(e => e.PaymentReference == "T1003");
        Assert.Equal("Health", health.Category);

        var movies = result.Expenses.First(e => e.PaymentReference == "T1004");
        Assert.Equal("Entertainment", movies.Category);

        var shopping = result.Expenses.First(e => e.PaymentReference == "T1005");
        Assert.Equal("Shopping", shopping.Category);

        var restaurant = result.Expenses.First(e => e.PaymentReference == "T1006");
        Assert.Equal("Restaurants", restaurant.Category);

        // Chart segments should reflect all 6 categories
        Assert.Equal(6, result.ChartSegments.Count);
    }

    [Fact]
    public async Task ProcessCsvStreamAsync_WithVyayaExportCsv_ParsesCorrectly()
    {
        var csv = @"Date,Merchant / Description,Amount,Currency,Category,Payment Method,Entry Type,Note,UPI ID,Payment Reference,Status
""20/11/2026"",""Supermarket Grocery"",850.50,""INR"",""Groceries"",""Upi"",""UPI Scan"",""Weekly ration"",""store@upi"",""REF101"",""Paid""
""19/11/2026"",""Coffee Shop"",180.00,""INR"",""Food"",""Cash"",""Manual"",""Latte"","""","""",""Recorded""";

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));
        var result = await _importService.ProcessCsvStreamAsync(stream, "vyaya_export.csv");

        Assert.Equal(2, result.TotalExpensesCount);
        Assert.Equal(1030.50m, result.TotalAmount);

        var first = result.Expenses[0];
        Assert.Equal("Supermarket Grocery", first.MerchantName);
        Assert.Equal("Groceries", first.Category);
        Assert.Equal(850.50m, first.Amount);
        Assert.Equal("REF101", first.PaymentReference);

        var second = result.Expenses[1];
        Assert.Equal("Coffee Shop", second.MerchantName);
        Assert.Equal("Food", second.Category);
        Assert.Equal(180m, second.Amount);
    }

    [Fact]
    public void ParseCsvLine_HandlesQuotesAndCommasProperly()
    {
        var line = @"""Nov 20, 2026"",7:20 PM,""Paid to ROSHAN, Partner"",T2611201920307648796771,8625961210,DEBIT,""Paid by """"SBI Card"""""",100";
        var fields = CsvImportService.ParseCsvLine(line);

        Assert.Equal("Nov 20, 2026", fields[0]);
        Assert.Equal("7:20 PM", fields[1]);
        Assert.Equal("Paid to ROSHAN, Partner", fields[2]);
        Assert.Equal("T2611201920307648796771", fields[3]);
        Assert.Equal("8625961210", fields[4]);
        Assert.Equal("DEBIT", fields[5]);
        Assert.Equal("Paid by \"SBI Card\"", fields[6]);
        Assert.Equal("100", fields[7]);
    }

    [Fact]
    public async Task ImportToDatabaseAsync_DeduplicatesExistingExpenses()
    {
        var exp1 = new Expense
        {
            Id = Guid.NewGuid(),
            MerchantName = "Smart Point",
            Amount = 150m,
            PaymentReference = "TXN_EXISTING_1",
            ExpenseDateUtc = DateTime.UtcNow
        };
        _expenseRepo.Expenses.Add(exp1);

        var newExpenses = new List<Expense>
        {
            new() { Id = Guid.NewGuid(), MerchantName = "Smart Point", Amount = 150m, PaymentReference = "TXN_EXISTING_1" }, // Duplicate ref
            new() { Id = Guid.NewGuid(), MerchantName = "Uber Trip", Amount = 220m, PaymentReference = "TXN_NEW_2" },          // New
            new() { Id = Guid.NewGuid(), MerchantName = "Coffee House", Amount = 80m, PaymentReference = "TXN_NEW_3" }         // New
        };

        var (inserted, skipped) = await _importService.ImportToDatabaseAsync(newExpenses);

        Assert.Equal(2, inserted);
        Assert.Equal(1, skipped);
        Assert.Equal(3, _expenseRepo.Expenses.Count);
    }

    [Fact]
    public async Task ImportToDatabaseAsync_WithRealSqliteRepository_InsertsAndDeduplicatesWithoutOrderByError()
    {
        var tempDbPath = Path.Combine(Path.GetTempPath(), $"vyaya_test_{Guid.NewGuid():N}.db3");
        try
        {
            var db = new AppDatabase(tempDbPath);
            var expenseRepo = new ExpenseRepository(db);
            var categoryRepo = new CategoryRepository(db);
            var service = new CsvImportService(expenseRepo, categoryRepo);

            var csv = @"Date,Time,Transaction Details,Transaction ID,UTR,Transaction Type,Credit/debit instrument,Amount,,,,
""Nov 20, 2026"",7:20 PM,Paid to ROSHAN,T2611201920307648796771,8625961210,DEBIT,Paid by XXXX249490,100,,,,
""Nov 19, 2026"",6:34 PM,Paid to Amazon Pay Groceries,T2611191834365497068999,281067148240,DEBIT,Paid by 653047XXXXXXXX44,176,,,,";

            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));
            var parsed = await service.ProcessCsvStreamAsync(stream, "test.csv");

            var (insertedFirst, skippedFirst) = await service.ImportToDatabaseAsync(parsed.Expenses);
            Assert.Equal(2, insertedFirst);
            Assert.Equal(0, skippedFirst);

            // Second import must query SQLite via GetAllAsync() and deduplicate cleanly
            var (insertedSecond, skippedSecond) = await service.ImportToDatabaseAsync(parsed.Expenses);
            Assert.Equal(0, insertedSecond);
            Assert.Equal(2, skippedSecond);

            var all = await expenseRepo.GetAllAsync();
            Assert.Equal(2, all.Count);
            Assert.Equal("ROSHAN", all[0].MerchantName);
        }
        finally
        {
            if (File.Exists(tempDbPath))
                File.Delete(tempDbPath);
        }
    }
}
