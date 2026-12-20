using System.Text.Json.Serialization;

namespace Vyaya.Services;

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(HealthResponseDto))]
[JsonSerializable(typeof(ErrorResponseDto))]
[JsonSerializable(typeof(OkResponseDto))]
[JsonSerializable(typeof(LoginRequestDto))]
[JsonSerializable(typeof(LoginResponseDto))]
[JsonSerializable(typeof(AuthStatusResponseDto))]
[JsonSerializable(typeof(ExpenseDto))]
[JsonSerializable(typeof(List<ExpenseDto>))]
[JsonSerializable(typeof(CreateExpenseRequestDto))]
[JsonSerializable(typeof(UpdateExpenseRequestDto))]
[JsonSerializable(typeof(UpdateExpenseStatusRequestDto))]
[JsonSerializable(typeof(CategoryDto))]
[JsonSerializable(typeof(List<CategoryDto>))]
[JsonSerializable(typeof(CreateCategoryRequestDto))]
[JsonSerializable(typeof(CategorySummaryDto))]
[JsonSerializable(typeof(List<CategorySummaryDto>))]
[JsonSerializable(typeof(PaymentMethodSummaryDto))]
[JsonSerializable(typeof(List<PaymentMethodSummaryDto>))]
[JsonSerializable(typeof(MonthlySummaryDto))]
[JsonSerializable(typeof(List<MonthlySummaryDto>))]
[JsonSerializable(typeof(SmsDraftDto))]
[JsonSerializable(typeof(List<SmsDraftDto>))]
[JsonSerializable(typeof(SmsPendingResponseDto))]
[JsonSerializable(typeof(ApproveSmsRequestDto))]
[JsonSerializable(typeof(SmsScanResponseDto))]
[JsonSerializable(typeof(RestoreSmsResponseDto))]
[JsonSerializable(typeof(CsvAnalyzeResponseDto))]
[JsonSerializable(typeof(CsvImportRequestDto))]
[JsonSerializable(typeof(CsvImportResponseDto))]
[JsonSerializable(typeof(AppStatsDto))]
public partial class LocalWebJsonContext : JsonSerializerContext
{
}
