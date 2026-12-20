namespace Vyaya.Services;

public record HealthResponseDto(string Status, string App);
public record ErrorResponseDto(string Error);
public record OkResponseDto(bool Ok, string Message);

public record LoginRequestDto(string Pin);
public record LoginResponseDto(bool Authenticated, string? Token = null, string? Message = null);
public record AuthStatusResponseDto(bool Authenticated);

public record ExpenseDto(
    Guid Id,
    decimal Amount,
    string Currency,
    string? MerchantName,
    string DisplayTitle,
    string Category,
    string PaymentMethod,
    string EntryType,
    string Status,
    string StatusText,
    string StatusColor,
    DateTime ExpenseDate,
    string FormattedDate,
    string FormattedDateTime,
    string FormattedAmount,
    string? Note,
    string? UpiId,
    string? UpiTransactionNote,
    string? PaymentReference);

public record CreateExpenseRequestDto(
    decimal Amount,
    string? MerchantName,
    string Category,
    string PaymentMethod,
    string? Note,
    DateTime? ExpenseDate,
    string? Status = null,
    string? UpiId = null,
    string? PaymentReference = null);

public record UpdateExpenseRequestDto(
    decimal Amount,
    string? MerchantName,
    string Category,
    string PaymentMethod,
    string? Note,
    DateTime? ExpenseDate,
    string? Status,
    string? UpiId,
    string? PaymentReference);

public record UpdateExpenseStatusRequestDto(string Status, string? PaymentReference = null);

public record CategoryDto(int Id, string Name, string Icon, string ColorHex, bool IsDefault, string? Keywords);
public record CreateCategoryRequestDto(string Name, string? Icon, string? ColorHex);

public record CategorySummaryDto(
    string CategoryName,
    decimal TotalAmount,
    double Percentage,
    int Count,
    string Icon,
    string ColorHex,
    string FormattedAmount,
    string FormattedPercentage);

public record PaymentMethodSummaryDto(
    string PaymentMethod,
    string Name,
    decimal TotalAmount,
    double Percentage,
    int Count,
    string Icon,
    string ColorHex,
    string FormattedAmount,
    string FormattedPercentage);

public record MonthlySummaryDto(
    int Year,
    int Month,
    string MonthName,
    decimal TotalAmount,
    int TransactionCount,
    decimal AverageAmount,
    string FormattedTotalAmount,
    string FormattedAverageAmount,
    List<CategorySummaryDto> CategoryTotals,
    List<PaymentMethodSummaryDto> PaymentMethodTotals);

public record SmsDraftDto(
    Guid Id,
    string Sender,
    string RawMessage,
    DateTime TransactionDate,
    string FormattedDateTime,
    decimal Amount,
    string FormattedAmount,
    string? MerchantName,
    string DisplayTitle,
    string Category,
    string PaymentMethod,
    string? Reference,
    string? Note);

public record SmsPendingResponseDto(
    int PendingCount,
    int DismissedCount,
    List<SmsDraftDto> Drafts);

public record ApproveSmsRequestDto(
    decimal? Amount = null,
    string? MerchantName = null,
    string? Category = null,
    string? PaymentMethod = null,
    DateTime? TransactionDate = null,
    string? Note = null);

public record SmsScanResponseDto(
    bool PermissionGranted,
    int TotalMessagesScanned,
    int NewDraftsAdded,
    int PendingCount,
    int DismissedCount);

public record RestoreSmsResponseDto(int RestoredCount, int PendingCount, int DismissedCount);

public record CsvAnalyzeResponseDto(
    string FileName,
    string StatementTitle,
    string AccountOrPhone,
    string Duration,
    int TotalRecords,
    int TotalExpensesCount,
    decimal TotalAmount,
    decimal AverageAmount,
    string FormattedTotalAmount,
    string FormattedAverageAmount,
    List<CategorySummaryDto> CategorySummaries,
    List<CreateExpenseRequestDto> Expenses);

public record CsvImportRequestDto(List<CreateExpenseRequestDto> Expenses);
public record CsvImportResponseDto(int Inserted, int Skipped);

public record AppStatsDto(
    int TotalExpensesCount,
    decimal TotalLifetimeSpend,
    string FormattedLifetimeSpend,
    int PendingSmsCount,
    int DismissedSmsCount,
    string DisplayVersion,
    string AppVersion,
    List<string> PaymentMethods,
    List<string> Statuses);
