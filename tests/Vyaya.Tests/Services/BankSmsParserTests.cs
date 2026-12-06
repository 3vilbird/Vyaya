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
    [InlineData("Rs.2047.00 debited from A/c XX1234 and VPA merchant@okaxis has been credited Ref 123456789012", 2047)]
    [InlineData("Rs.1500 spent on HDFC Credit Card XX1234 at Amazon. Available credit limit: Rs.98,500", 1500)]
    [InlineData("Rs.3500 transferred from A/c XX1234 to Landlord via IMPS Ref 998877665544", 3500)]
    [InlineData("Debit INR. 2047 from A/c XX1234 via UPI/123456789012 at Store", 2047)]
    [InlineData("2047 INR Dr from A/c XX1234 to Vendor Ref. No. 9876543210", 2047)]
    [InlineData("ATM WDL of Rs.2000 from Card XX4567 on 06-12-26", 2000)]
    [InlineData("UPI Payment Rs.650 to Swiggy successful Ref 112233445566", 650)]
    public void TryParseDebitSms_HandlesPayeeCreditedAvailableLimitAndTransferred(string sms, double expected)
    {
        var draft = _parser.TryParseDebitSms("AD-BANK", sms, DateTime.UtcNow);

        Assert.NotNull(draft);
        Assert.Equal((decimal)expected, draft!.Amount);
    }

    [Theory]
    [InlineData("482910 is your OTP for Rs.500.00 transaction at Amazon. Do not share OTP with anyone.")]
    [InlineData("Apply for HDFC Debit Card and get Rs.500 cashback!")]
    [InlineData("Your credit card bill payment of Rs.2047 is due on 10-12-26.")]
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

    [Fact]
    public async Task SmsReviewCoordinator_DeduplicatesBroadcastVsInboxAcrossTimeBoundaryAndConcurrency()
    {
        var tempDbPath = Path.Combine(Path.GetTempPath(), $"vyaya_sms_dedup_{Guid.NewGuid():N}.db3");
        try
        {
            var db = new AppDatabase(tempDbPath);
            var coordinator = new SmsReviewCoordinator(
                new SmsDraftRepository(db),
                new ExpenseRepository(db),
                new CategoryRepository(db));

            var sms = "Sent Rs.2047 From HDFC Bank A/C *4949 To BESCOM BILL Ref 612345678999";

            // Broadcast arrives with SMSC timestamp at :04; Inbox records row at :07 (crosses 5s bucket) with slightly different sender format
            var broadcastDraft = _parser.TryParseDebitSms("HDFCBK", sms, new DateTime(2026, 12, 6, 12, 0, 4, DateTimeKind.Utc));
            var inboxDraft = _parser.TryParseDebitSms("AD-HDFCBK", sms, new DateTime(2026, 12, 6, 12, 0, 7, DateTimeKind.Utc));

            Assert.NotNull(broadcastDraft);
            Assert.NotNull(inboxDraft);
            Assert.NotEqual(broadcastDraft!.Fingerprint, inboxDraft!.Fingerprint);

            // Simulate simultaneous save from SmsBroadcastReceiver and ContentObserver inbox scan
            var results = await Task.WhenAll(
                coordinator.SaveParsedDraftsAsync(new[] { broadcastDraft }),
                coordinator.SaveParsedDraftsAsync(new[] { inboxDraft }));

            Assert.Equal(1, results.Sum());
            Assert.Equal(1, await coordinator.GetPendingCountAsync());

            // A genuinely distinct second transaction 1 minute later with a different Ref MUST still be added
            var secondTxn = _parser.TryParseDebitSms(
                "AD-HDFCBK",
                "Sent Rs.2047 From HDFC Bank A/C *4949 To BESCOM BILL Ref 612345679000",
                new DateTime(2026, 12, 6, 12, 1, 0, DateTimeKind.Utc));
            Assert.NotNull(secondTxn);
            Assert.Equal(1, await coordinator.SaveParsedDraftsAsync(new[] { secondTxn! }));
            Assert.Equal(2, await coordinator.GetPendingCountAsync());
        }
        finally
        {
            if (File.Exists(tempDbPath))
                File.Delete(tempDbPath);
        }
    }

    [Fact]
    public async Task SmsDraftRepository_AutoCleansLegacyDuplicatePendingRowsOnRead()
    {
        var tempDbPath = Path.Combine(Path.GetTempPath(), $"vyaya_sms_legacy_{Guid.NewGuid():N}.db3");
        try
        {
            var db = new AppDatabase(tempDbPath);
            var repo = new SmsDraftRepository(db);

            var sms = "Rs.500.00 debited from A/c XX1234 to SWIGGY Ref 999888777666";
            var d1 = _parser.TryParseDebitSms("HDFCBK", sms, new DateTime(2026, 12, 6, 10, 0, 4, DateTimeKind.Utc))!;
            var d2 = _parser.TryParseDebitSms("AD-HDFCBK", sms, new DateTime(2026, 12, 6, 10, 0, 7, DateTimeKind.Utc))!;

            // Simulate two duplicate rows already persisted in SQLite by an earlier build
            await repo.InsertAsync(d1);
            await repo.InsertAsync(d2);

            var pending = await repo.GetPendingAsync();
            Assert.Single(pending);
            Assert.Equal(1, await repo.GetPendingCountAsync());

            // Dismissing and then restoring recovers the non-duplicate dismissed draft cleanly
            pending[0].ReviewStatus = SmsDraftReviewStatus.Dismissed;
            await repo.UpdateAsync(pending[0]);
            Assert.Equal(2, await repo.GetDismissedCountAsync());

            int restored = await repo.RestoreDismissedAsync();
            Assert.Equal(1, restored);
            Assert.Equal(1, await repo.GetPendingCountAsync());
        }
        finally
        {
            if (File.Exists(tempDbPath))
                File.Delete(tempDbPath);
        }
    }

    [Fact]
    public async Task SmsParserAndRepository_StripCarrierPduTrailerAndDeduplicateLegacyPair()
    {
        var tempDbPath = Path.Combine(Path.GetTempPath(), $"vyaya_sms_trailer_{Guid.NewGuid():N}.db3");
        try
        {
            var broadcastRaw = "Spent INR 100 using Axis Bank Credit Card no. XX3944 on 06-12-26 15:22:01 IST at Redbus Indi. Avl limit: INR 692308.92. Not you? SMS BLOCK 3944 to +919951860002.*/=zjYVhQ";
            var inboxRaw = "Spent INR 100 using Axis Bank Credit Card no. XX3944 on 06-12-26 15:22:01 IST at Redbus Indi. Avl limit: INR 692308.92. Not you? SMS BLOCK 3944 to +919951860002.";

            var parsedBroadcast = _parser.TryParseDebitSms("+918296220239", broadcastRaw, new DateTime(2026, 12, 6, 15, 22, 23, DateTimeKind.Utc));
            var parsedInbox = _parser.TryParseDebitSms("+918296220239", inboxRaw, new DateTime(2026, 12, 6, 15, 22, 25, DateTimeKind.Utc));

            Assert.NotNull(parsedBroadcast);
            Assert.NotNull(parsedInbox);
            Assert.Equal(100m, parsedBroadcast!.Amount);
            Assert.Equal(parsedInbox!.RawMessage, parsedBroadcast.RawMessage);
            Assert.DoesNotContain("zjYVhQ", parsedBroadcast.RawMessage);

            var db = new AppDatabase(tempDbPath);
            var repo = new SmsDraftRepository(db);

            // Also simulate legacy pre-fix pair already in SQLite where one row still has the trailer
            var legacyBroadcast = new SmsTransactionDraft
            {
                Id = Guid.NewGuid(),
                Fingerprint = "fp1",
                Sender = "+918296220239",
                RawMessage = broadcastRaw,
                TransactionDateUtc = new DateTime(2026, 12, 6, 15, 22, 23, DateTimeKind.Utc),
                CreatedAtUtc = new DateTime(2026, 12, 6, 15, 22, 26, DateTimeKind.Utc),
                Amount = 100m,
                ReviewStatus = SmsDraftReviewStatus.Pending
            };
            var legacyInbox = new SmsTransactionDraft
            {
                Id = Guid.NewGuid(),
                Fingerprint = "fp2",
                Sender = "+918296220239",
                RawMessage = inboxRaw,
                TransactionDateUtc = new DateTime(2026, 12, 6, 15, 22, 25, DateTimeKind.Utc),
                CreatedAtUtc = new DateTime(2026, 12, 6, 15, 22, 33, DateTimeKind.Utc),
                Amount = 100m,
                ReviewStatus = SmsDraftReviewStatus.Pending
            };

            await repo.InsertAsync(legacyBroadcast);
            await repo.InsertAsync(legacyInbox);

            var pending = await repo.GetPendingAsync();
            Assert.Single(pending);
            Assert.Equal(1, await repo.GetPendingCountAsync());
        }
        finally
        {
            if (File.Exists(tempDbPath))
                File.Delete(tempDbPath);
        }
    }
}
