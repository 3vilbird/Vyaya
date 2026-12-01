using Vyaya.Models;

namespace Vyaya.Services;

public interface IBankSmsParser
{
    SmsTransactionDraft? TryParseDebitSms(
        string sender,
        string body,
        DateTime receivedAtUtc,
        Dictionary<string, Category>? categoryMeta = null);
}
