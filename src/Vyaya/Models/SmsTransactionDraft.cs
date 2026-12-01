using System.Globalization;
using SQLite;

namespace Vyaya.Models;

public enum SmsDraftReviewStatus
{
    Pending = 0,
    Approved = 1,
    Dismissed = 2
}

[Table("SmsTransactionDrafts")]
public class SmsTransactionDraft
{
    [PrimaryKey]
    public Guid Id { get; set; } = Guid.NewGuid();

    [Indexed(Unique = true), NotNull, MaxLength(128)]
    public string Fingerprint { get; set; } = string.Empty;

    [MaxLength(64)]
    public string Sender { get; set; } = string.Empty;

    [NotNull]
    public string RawMessage { get; set; } = string.Empty;

    [Indexed]
    public DateTime TransactionDateUtc { get; set; } = DateTime.UtcNow;

    [NotNull]
    public decimal Amount { get; set; }

    [MaxLength(250)]
    public string? MerchantName { get; set; }

    [MaxLength(100)]
    public string Category { get; set; } = "Other";

    public PaymentMethod PaymentMethod { get; set; } = PaymentMethod.Upi;

    [MaxLength(250)]
    public string? Reference { get; set; }

    public string? Note { get; set; }

    [Indexed]
    public SmsDraftReviewStatus ReviewStatus { get; set; } = SmsDraftReviewStatus.Pending;

    public Guid? ApprovedExpenseId { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    [Ignore]
    public DateTime EffectiveDateLocal => TransactionDateUtc.ToLocalTime();

    [Ignore]
    public string FormattedDateTime => EffectiveDateLocal.ToString("dd MMM yyyy, hh:mm tt", CultureInfo.InvariantCulture);

    [Ignore]
    public string FormattedAmount
    {
        get
        {
            var culture = new CultureInfo("en-IN");
            return Amount % 1 == 0
                ? $"₹{Amount.ToString("N0", culture)}"
                : $"₹{Amount.ToString("N2", culture)}";
        }
    }

    [Ignore]
    public string DisplayTitle => !string.IsNullOrWhiteSpace(MerchantName)
        ? MerchantName
        : (!string.IsNullOrWhiteSpace(Sender) ? $"Bank Alert ({Sender})" : "Bank Deduction");

    [Ignore]
    public string PaymentMethodDisplay => PaymentMethod switch
    {
        PaymentMethod.Upi => "UPI",
        PaymentMethod.CreditCard => "Credit Card",
        PaymentMethod.DebitCard => "Debit Card",
        PaymentMethod.BankTransfer => "Bank Transfer",
        PaymentMethod.Cash => "Cash",
        _ => "Other"
    };
}
