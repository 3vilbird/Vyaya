using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Vyaya.Models;

namespace Vyaya.Services;

public partial class BankSmsParser : IBankSmsParser
{
    private static readonly string[] RejectSignals = new[]
    {
        "one time password",
        "one-time password",
        "verification code",
        "do not share otp",
        "do not share this otp",
        "is your otp",
        "otp is",
        "use otp",
        "pre-approved",
        "apply now",
        "loan offer",
        "credit limit increase",
        "minimum amount due",
        "minimum payment",
        "is due",
        "bill is due",
        "payment is due",
        "payment due",
        "payment reminder",
        "declined",
        "unsuccessful",
        "has failed",
        "txn failed",
        "payment failed",
        "is reversed",
        "has been reversed",
        "credited to your",
        "has been credited with",
        "deposited in your",
        "deposited to your",
        "received in your",
        "refund of",
        "cashback of"
    };

    private static readonly string[] DebitSignals = new[]
    {
        "debited",
        "debitted",
        "autodebited",
        "upi debit",
        "auto debit",
        "auto-debit",
        "spent",
        "withdrawn",
        "wdl",
        "paid",
        "deducted",
        "sent",
        "transferred",
        "trf to",
        "trfd",
        "charged",
        "purchase",
        "upi txn",
        "pos txn",
        "ecom txn",
        "txn of",
        "transaction of",
        "card used",
        "has been used",
        "used at",
        "used for",
        "dr."
    };

    [GeneratedRegex(@"(?i)(?:(?<![A-Za-z0-9])(?:rs\.?|inr\.?)(?![A-Za-z])|₹)\s*[:.-]?\s*([0-9]{1,3}(?:,[0-9]{2,3})+(?:\.[0-9]{1,2})?|[0-9]+(?:\.[0-9]{1,2})?)(?![0-9])")]
    private static partial Regex CurrencyAmountRegex();

    [GeneratedRegex(@"(?i)(?<![0-9])([0-9]{1,3}(?:,[0-9]{2,3})+(?:\.[0-9]{1,2})?|[0-9]+(?:\.[0-9]{1,2})?)\s*(?:rs\.?|inr\.?|₹)(?![A-Za-z])")]
    private static partial Regex SuffixCurrencyAmountRegex();

    [GeneratedRegex(@"(?i)\b(?:debited|debitted|spent|paid|deducted|withdrawn|transferred|trfd|payment|debit|txn|amt|amount)\s*(?:by|for|with|of|to)?\s*[:.-]?\s*(?:rs\.?|inr\.?|₹)?\s*([0-9]{1,3}(?:,[0-9]{2,3})+(?:\.[0-9]{1,2})?|[0-9]+(?:\.[0-9]{1,2})?)(?![0-9])")]
    private static partial Regex ContextualAmountRegex();

    [GeneratedRegex(@"(?i)(?:\bdebit\b(?!\s*card)|\bpayment\b(?!\s*(?:failed|declined|due|reminder|received))|\bdr\b(?=\s*(?:from|by|to|of|for|rs\.?|inr|₹|[0-9/]))|(?<=(?:rs\.?|inr\.?|₹)\s*[0-9,.]+\s*)\bdr\b)")]
    private static partial Regex ExtraDebitVerbRegex();

    [GeneratedRegex(@"(?i)(?:\b(?:(?:UPI\s*)?Ref(?:\.?\s*No\.?)?|UTR|RRN|Txn(?:\s*(?:Id|No|#))?|Transaction\s*Id)\s*[:.#-]?\s*([A-Za-z0-9]{6,24})|\bUPI\/([0-9]{8,20}))")]
    private static partial Regex ReferenceRegex();

    [GeneratedRegex(@"(?i)\b(?:to\s+VPA|VPA)\s+([A-Za-z0-9.\-_]+@[A-Za-z0-9]+)(?:\s*\(([^)]+)\))?")]
    private static partial Regex VpaMerchantRegex();

    [GeneratedRegex(@"(?i)\bInfo\s*:\s*(?:UPI\/[0-9]+\/)?([^.;\n\r]+)")]
    private static partial Regex InfoMerchantRegex();

    [GeneratedRegex(@"(?i)\b(?:at|to|paid\s+to|towards|for)\s+([A-Za-z0-9][A-Za-z0-9\s&'.,\-_*@]{1,45}?)(?=\s+(?:on\s+\d|via|using|from|ref|upi|utr|avl|bal|if\s+not|not\s+you)|[.;\n\r]|$)")]
    private static partial Regex GenericMerchantRegex();

    [GeneratedRegex(@"(?i)\b(?:A\/c|Acct|Account|Card)\s*(?:ending\s*(?:with\s*)?|no\.?\s*)?([X*x]{1,}[0-9]{3,4}|[0-9]{4})")]
    private static partial Regex InstrumentRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"\s*\*/=[A-Za-z0-9+/=_-]{4,24}\s*$")]
    private static partial Regex CarrierTrailerRegex();

    public static string NormalizeSmsBody(string body)
    {
        var singleSpaced = WhitespaceRegex().Replace(body.Trim(), " ");
        return CarrierTrailerRegex().Replace(singleSpaced, string.Empty).Trim();
    }

    public string DiagnoseRejectionReason(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return "empty";

        var normalizedBody = NormalizeSmsBody(body);
        var lower = normalizedBody.ToLowerInvariant();

        foreach (var signal in RejectSignals)
        {
            if (lower.Contains(signal, StringComparison.Ordinal))
                return $"reject:{signal}";
        }

        if (!HasDebitSignal(lower))
            return "no_debit_verb";

        if (IsCreditOnlyAlert(lower))
        {
            return "credited_alert";
        }

        var amount = ExtractAmount(normalizedBody);
        if (!amount.HasValue || amount.Value <= 0)
            return "no_amount";

        return "ok";
    }

    public SmsTransactionDraft? TryParseDebitSms(
        string sender,
        string body,
        DateTime receivedAtUtc,
        Dictionary<string, Category>? categoryMeta = null)
    {
        if (string.IsNullOrWhiteSpace(body))
            return null;

        var normalizedBody = NormalizeSmsBody(body);
        var lower = normalizedBody.ToLowerInvariant();

        // Reject OTPs, spam, failed transactions, and pure credit notifications
        foreach (var signal in RejectSignals)
        {
            if (lower.Contains(signal, StringComparison.Ordinal))
                return null;
        }

        // Handle "credited" carefully: reject if it's a credit alert without a primary debit verb
        if (!HasDebitSignal(lower))
            return null;

        // Avoid balance-only or credit alerts that mention "debited" only in a disclaimer, e.g. "credited ... if not debited"
        if (IsCreditOnlyAlert(lower))
        {
            return null;
        }

        var amount = ExtractAmount(normalizedBody);
        if (!amount.HasValue || amount.Value <= 0)
            return null;

        var utcTime = receivedAtUtc.Kind == DateTimeKind.Utc
            ? receivedAtUtc
            : receivedAtUtc.ToUniversalTime();

        var paymentMethod = DetectPaymentMethod(lower);
        var reference = ExtractReference(normalizedBody);
        var merchant = ExtractMerchant(normalizedBody, sender);
        var category = CategoryClassifier.Classify(merchant, normalizedBody, categoryMeta);
        var instrument = ExtractInstrument(normalizedBody);

        var noteParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(sender))
            noteParts.Add($"SMS from {sender.Trim()}");
        if (!string.IsNullOrWhiteSpace(instrument))
            noteParts.Add(instrument);

        return new SmsTransactionDraft
        {
            Id = Guid.NewGuid(),
            Fingerprint = ComputeFingerprint(sender, utcTime, normalizedBody),
            Sender = sender.Trim(),
            RawMessage = normalizedBody,
            TransactionDateUtc = utcTime,
            Amount = amount.Value,
            MerchantName = merchant,
            Category = category,
            PaymentMethod = paymentMethod,
            Reference = reference,
            Note = noteParts.Count > 0 ? string.Join(" • ", noteParts) : null,
            ReviewStatus = SmsDraftReviewStatus.Pending,
            CreatedAtUtc = DateTime.UtcNow
        };
    }

    public static string ComputeFingerprint(string sender, DateTime utcTime, string normalizedBody)
    {
        var epochSeconds = new DateTimeOffset(utcTime).ToUnixTimeSeconds();
        // Round to 5-second bucket so slightly different delivery timestamps from broadcast vs inbox match
        var bucket = epochSeconds / 5;
        var input = $"{sender.Trim().ToUpperInvariant()}|{bucket}|{normalizedBody}";
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes);
    }

    private static decimal? ExtractAmount(string body)
    {
        var match = CurrencyAmountRegex().Match(body);
        if (!match.Success)
            match = SuffixCurrencyAmountRegex().Match(body);
        if (!match.Success)
            match = ContextualAmountRegex().Match(body);

        if (!match.Success)
            return null;

        var raw = match.Groups[1].Value.Replace(",", "", StringComparison.Ordinal);
        return decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount)
            ? amount
            : null;
    }

    private static bool HasDebitSignal(string lower)
    {
        return DebitSignals.Any(d => ContainsWordOrPhrase(lower, d)) ||
               ExtraDebitVerbRegex().IsMatch(lower);
    }

    private static bool IsCreditOnlyAlert(string lower)
    {
        if (!lower.Contains("credited", StringComparison.Ordinal) &&
            !lower.Contains("received from", StringComparison.Ordinal))
        {
            return false;
        }

        return !lower.Contains("debited", StringComparison.Ordinal) &&
               !lower.Contains("debitted", StringComparison.Ordinal) &&
               !lower.Contains("spent", StringComparison.Ordinal) &&
               !lower.Contains("deducted", StringComparison.Ordinal);
    }

    private static PaymentMethod DetectPaymentMethod(string lower)
    {
        if (lower.Contains("upi", StringComparison.Ordinal) ||
            lower.Contains("vpa", StringComparison.Ordinal) ||
            lower.Contains('@', StringComparison.Ordinal))
        {
            return PaymentMethod.Upi;
        }

        if (lower.Contains("credit card", StringComparison.Ordinal) ||
            lower.Contains("cc ", StringComparison.Ordinal))
        {
            return PaymentMethod.CreditCard;
        }

        if (lower.Contains("debit card", StringComparison.Ordinal) ||
            lower.Contains("atm", StringComparison.Ordinal) ||
            lower.Contains("pos ", StringComparison.Ordinal) ||
            lower.Contains("dc ", StringComparison.Ordinal))
        {
            return PaymentMethod.DebitCard;
        }

        if (lower.Contains("neft", StringComparison.Ordinal) ||
            lower.Contains("imps", StringComparison.Ordinal) ||
            lower.Contains("rtgs", StringComparison.Ordinal) ||
            lower.Contains("netbanking", StringComparison.Ordinal))
        {
            return PaymentMethod.BankTransfer;
        }

        // Real-world HDFC/bank UPI alerts often say "Sent Rs.X From ... To ... Ref <12-digit RRN>" without literally mentioning "UPI"
        if (lower.StartsWith("sent ", StringComparison.Ordinal) ||
            lower.Contains(" sent ", StringComparison.Ordinal))
        {
            return PaymentMethod.Upi;
        }

        return PaymentMethod.BankTransfer;
    }

    private static string? ExtractReference(string body)
    {
        var match = ReferenceRegex().Match(body);
        if (!match.Success)
            return null;

        var raw = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
        return string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
    }

    private static string? ExtractInstrument(string body)
    {
        var match = InstrumentRegex().Match(body);
        return match.Success ? match.Value.Trim() : null;
    }

    private static string ExtractMerchant(string body, string sender)
    {
        var infoMatch = InfoMerchantRegex().Match(body);
        if (infoMatch.Success)
        {
            var infoVal = CleanMerchant(infoMatch.Groups[1].Value);
            if (!string.IsNullOrWhiteSpace(infoVal))
                return infoVal;
        }

        var vpaMatch = VpaMerchantRegex().Match(body);
        if (vpaMatch.Success)
        {
            var friendly = vpaMatch.Groups[2].Success ? CleanMerchant(vpaMatch.Groups[2].Value) : string.Empty;
            var vpa = vpaMatch.Groups[1].Value.Trim();
            return !string.IsNullOrWhiteSpace(friendly) ? friendly : vpa;
        }

        var genericMatch = GenericMerchantRegex().Match(body);
        if (genericMatch.Success)
        {
            var candidate = CleanMerchant(genericMatch.Groups[1].Value);
            if (!string.IsNullOrWhiteSpace(candidate) &&
                !candidate.StartsWith("A/c", StringComparison.OrdinalIgnoreCase) &&
                !candidate.StartsWith("Acct", StringComparison.OrdinalIgnoreCase) &&
                !candidate.StartsWith("Account", StringComparison.OrdinalIgnoreCase))
            {
                return candidate;
            }
        }

        if (body.Contains("ATM", StringComparison.OrdinalIgnoreCase))
            return "ATM Withdrawal";

        return !string.IsNullOrWhiteSpace(sender) ? $"Bank Debit ({sender.Trim()})" : "Bank Debit";
    }

    private static string CleanMerchant(string raw)
    {
        var cleaned = raw.Trim(' ', '.', ',', '-', ':', ';', '*', '/');
        if (cleaned.Length > 80)
            cleaned = cleaned[..80].Trim();
        return cleaned;
    }

    private static bool ContainsWordOrPhrase(string text, string phrase)
    {
        var idx = text.IndexOf(phrase, StringComparison.Ordinal);
        if (idx < 0)
            return false;

        bool startOk = idx == 0 || !char.IsLetterOrDigit(text[idx - 1]);
        int end = idx + phrase.Length;
        bool endOk = end >= text.Length || !char.IsLetterOrDigit(text[end]);
        return startOk && endOk;
    }
}
