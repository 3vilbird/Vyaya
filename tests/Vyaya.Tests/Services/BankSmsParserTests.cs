using Vyaya.Data;
using Vyaya.Models;
using Vyaya.Services;
using Xunit;

namespace Vyaya.Tests.Services;

public class BankSmsParserTests
{
    private readonly BankSmsParser _parser = new();

    [Fact]
    public void TryParseDebitSms_ParsesHdfcUpiDebitCorrectly()
    {
        var sms = "Sent Rs.450.00 From HDFC Bank A/C *4949 On 01/12/26 To SWIGGY Ref 612345678901 Not You? Call 18002586161";
        var receivedUtc = new DateTime(2026, 12, 1, 8, 15, 0, DateTimeKind.Utc);

        var draft = _parser.TryParseDebitSms("AD-HDFCBK", sms, receivedUtc);

        Assert.NotNull(draft);
        Assert.Equal(450.00m, draft!.Amount);
        Assert.Equal(PaymentMethod.Upi, draft.PaymentMethod);
        Assert.Equal("Restaurants", draft.Category);
        Assert.Contains("SWIGGY", draft.MerchantName!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("612345678901", draft.Reference);
        Assert.Equal(SmsDraftReviewStatus.Pending, draft.ReviewStatus);
    }

    [Fact]
    public void TryParseDebitSms_ParsesSbiUpiVpaDebitWithCommas()
    {
        var sms = "Dear UPI user A/C X1234 debited by 1,250.50 on date 01Dec26 trf to VPA apollopharmacy@okicici Refno 533219876543. If not u? call 1800111109 -SBI";
        var receivedUtc = new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);

        var draft = _parser.TryParseDebitSms("VM-SBIUPI", sms, receivedUtc);

        Assert.NotNull(draft);
        Assert.Equal(1250.50m, draft!.Amount);
        Assert.Equal(PaymentMethod.Upi, draft.PaymentMethod);
        Assert.Equal("Health", draft.Category);
        Assert.Equal("apollopharmacy@okicici", draft.MerchantName);
        Assert.Equal("533219876543", draft.Reference);
    }

    [Fact]
    public void TryParseDebitSms_ParsesCreditCardSpend()
    {
        var sms = "INR 1,899.00 spent on ICICI Credit Card XX4567 on 01-Dec-26 at AMAZON INDIA. Avl Lmt: INR 98,101.00.";
        var receivedUtc = new DateTime(2026, 12, 1, 10, 30, 0, DateTimeKind.Utc);

        var draft = _parser.TryParseDebitSms("JM-ICICIB", sms, receivedUtc);

        Assert.NotNull(draft);
        Assert.Equal(1899.00m, draft!.Amount);
        Assert.Equal(PaymentMethod.CreditCard, draft.PaymentMethod);
        Assert.Equal("Shopping", draft.Category);
        Assert.Contains("AMAZON INDIA", draft.MerchantName!, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    // 4 digits (no comma, comma, decimals, ₹, contextual)
    [InlineData("Sent Rs.2047 From HDFC Bank A/C *4949 To BESCOM BILL Ref 123456789012", 2047)]
    [InlineData("Your A/c XX1234 debited for Rs. 2047.50 on 05-12-26 at BESCOM", 2047.50)]
    [InlineData("Sent Rs.2,047 From HDFC Bank A/C *4949 To BESCOM BILL Ref 123456789012", 2047)]
    [InlineData("Paid ₹2047 to Merchant Store via UPI Ref 987654321012", 2047)]
    [InlineData("Dear user, A/c X1234 debited by 2047 on 05Dec26 trf to Electricity Board", 2047)]
    // 5 digits (no comma, comma, decimals, contextual)
    [InlineData("INR 12345 spent on Card XX4567 at Electronics Store", 12345)]
    [InlineData("Your A/c XX1234 debited for Rs. 25,499.75 on 05-12-26 at Apple Store", 25499.75)]
    [InlineData("Dear user, A/c X1234 debited by 54321 on 05Dec26 trf to Laptop Store", 54321)]
    // 6 digits (no comma, Indian commas, decimals, contextual)
    [InlineData("Rs. 123456 debited from A/c XX1234 for Home Appliance Ref 112233445566", 123456)]
    [InlineData("Paid ₹246810.50 to Car Dealer via NEFT Ref 112233445566", 246810.50)]
    [InlineData("Rs. 1,25,000.75 debited from A/c XX1234 for Rent via NEFT Ref 112233445566", 125000.75)]
    [InlineData("Dear user, A/c X1234 debited by 150000 on 05Dec26 trf to Builder", 150000)]
    public void TryParseDebitSms_ParsesFourPlusDigitAmountsWithoutTruncation(string sms, double expected)
    {
        var draft = _parser.TryParseDebitSms("AD-BANK", sms, DateTime.UtcNow);

        Assert.NotNull(draft);
        Assert.Equal((decimal)expected, draft!.Amount);
    }

    [Theory]
    [InlineData("482910 is your OTP for Rs.500.00 transaction at Amazon. Do not share OTP with anyone.")]
    [InlineData("Your A/c XX1234 has been credited with INR 15,000.00 on 01-12-26 by NEFT.")]
    [InlineData("Transaction of Rs.320.00 on your HDFC Card XX1122 at Uber was declined due to insufficient limit.")]
    [InlineData("Congratulations! You have a pre-approved personal loan of Rs.5,00,000. Apply now!")]
    [InlineData("Refund of Rs.450.00 from Zomato has been credited to your account XX1234.")]
    public void TryParseDebitSms_IgnoresOtpCreditsDeclinedAndSpam(string sms)
    {
        var draft = _parser.TryParseDebitSms("AD-BANK", sms, DateTime.UtcNow);
        Assert.Null(draft);
    }

    [Fact]
    public async Task SmsReviewCoordinator_StoresPendingDraftsDeduplicatesAndApprovesIntoCorrectMonthLedger()
    {
        var tempDbPath = Path.Combine(Path.GetTempPath(), $"vyaya_sms_test_{Guid.NewGuid():N}.db3");
        try
        {
            var db = new AppDatabase(tempDbPath);
            var draftRepo = new SmsDraftRepository(db);
            var expenseRepo = new ExpenseRepository(db);
            var categoryRepo = new CategoryRepository(db);
            var coordinator = new SmsReviewCoordinator(draftRepo, expenseRepo, categoryRepo);

            var octUtc = new DateTime(2026, 10, 15, 11, 0, 0, DateTimeKind.Utc);
            var draft = _parser.TryParseDebitSms(
                "AD-HDFCBK",
                "Rs.320.00 debited from A/c XX4455 on 15-10-26 to VPA uber@okaxis (UPI Ref No 9876543210)",
                octUtc);
            Assert.NotNull(draft);

            // First insert saves 1 pending draft; duplicate fingerprint insert saves 0
            int addedFirst = await coordinator.SaveParsedDraftsAsync(new[] { draft! });
            int addedSecond = await coordinator.SaveParsedDraftsAsync(new[] { draft! });
            Assert.Equal(1, addedFirst);
            Assert.Equal(0, addedSecond);
            Assert.Equal(1, await coordinator.GetPendingCountAsync());

            // User reviews & edits before approving into actual month's ledger
            draft!.Amount = 340m;
            draft.Category = "Travel";
            draft.Note = "Airport cab";

            var savedExpense = await coordinator.ApproveDraftAsync(draft);

            // Pending queue is now empty and expense is recorded in October 2026 ledger
            Assert.Equal(0, await coordinator.GetPendingCountAsync());
            Assert.Equal(ExpenseStatus.Recorded, savedExpense.Status);
            Assert.Equal(340m, savedExpense.Amount);
            Assert.Equal("Travel", savedExpense.Category);
            Assert.Equal("Airport cab", savedExpense.Note);

            var octExpenses = await expenseRepo.GetByMonthAsync(2026, 10);
            Assert.Single(octExpenses);
            Assert.Equal(savedExpense.Id, octExpenses[0].Id);

            // Re-scanning the same SMS later must not re-add an already-approved SMS
            var reParsed = _parser.TryParseDebitSms(
                "AD-HDFCBK",
                "Rs.320.00 debited from A/c XX4455 on 15-10-26 to VPA uber@okaxis (UPI Ref No 9876543210)",
                octUtc);
            Assert.Equal(0, await coordinator.SaveParsedDraftsAsync(new[] { reParsed! }));
        }
        finally
        {
            if (File.Exists(tempDbPath))
                File.Delete(tempDbPath);
        }
    }
}
