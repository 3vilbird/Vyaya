using Vyaya.Models;

namespace Vyaya.Data;

public class SmsDraftRepository : ISmsDraftRepository
{
    private static readonly SemaphoreSlim InsertLock = new(1, 1);
    private readonly AppDatabase _database;

    public SmsDraftRepository(AppDatabase database)
    {
        _database = database;
    }

    public async Task<List<SmsTransactionDraft>> GetPendingAsync()
    {
        await _database.InitializeAsync();
        await InsertLock.WaitAsync();
        try
        {
            return await LoadAndDeduplicatePendingCoreAsync();
        }
        finally
        {
            InsertLock.Release();
        }
    }

    public async Task<int> GetPendingCountAsync()
    {
        var pending = await GetPendingAsync();
        return pending.Count;
    }

    public async Task<int> GetDismissedCountAsync()
    {
        await _database.InitializeAsync();
        return await _database.Connection.Table<SmsTransactionDraft>()
            .Where(d => d.ReviewStatus == SmsDraftReviewStatus.Dismissed)
            .CountAsync();
    }

    public async Task<int> RestoreDismissedAsync()
    {
        await _database.InitializeAsync();
        await InsertLock.WaitAsync();
        try
        {
            var all = await _database.Connection.Table<SmsTransactionDraft>().ToListAsync();
            var activeOrApproved = all
                .Where(d => d.ReviewStatus != SmsDraftReviewStatus.Dismissed)
                .ToList();

            var toRestore = new List<SmsTransactionDraft>();
            foreach (var dismissed in all
                .Where(d => d.ReviewStatus == SmsDraftReviewStatus.Dismissed)
                .OrderBy(d => d.CreatedAtUtc))
            {
                if (activeOrApproved.Any(a => IsDuplicateDraft(a, dismissed)))
                    continue;

                dismissed.ReviewStatus = SmsDraftReviewStatus.Pending;
                activeOrApproved.Add(dismissed);
                toRestore.Add(dismissed);
            }

            if (toRestore.Count == 0)
                return 0;

            await _database.Connection.UpdateAllAsync(toRestore);
            return toRestore.Count;
        }
        finally
        {
            InsertLock.Release();
        }
    }

    private async Task<List<SmsTransactionDraft>> LoadAndDeduplicatePendingCoreAsync()
    {
        var all = await _database.Connection.Table<SmsTransactionDraft>().ToListAsync();
        var approved = all
            .Where(d => d.ReviewStatus == SmsDraftReviewStatus.Approved)
            .ToList();

        var keptPending = new List<SmsTransactionDraft>();
        var staleDuplicates = new List<SmsTransactionDraft>();

        foreach (var candidate in all
            .Where(d => d.ReviewStatus == SmsDraftReviewStatus.Pending)
            .OrderBy(d => d.CreatedAtUtc))
        {
            bool isDupOfApproved = approved.Any(a => IsDuplicateDraft(a, candidate));
            bool isDupOfKeptPending = keptPending.Any(k => IsDuplicateDraft(k, candidate));

            if (isDupOfApproved || isDupOfKeptPending)
            {
                candidate.ReviewStatus = SmsDraftReviewStatus.Dismissed;
                staleDuplicates.Add(candidate);
            }
            else
            {
                keptPending.Add(candidate);
            }
        }

        if (staleDuplicates.Count > 0)
        {
            await _database.Connection.UpdateAllAsync(staleDuplicates);
        }

        return keptPending
            .OrderByDescending(d => d.TransactionDateUtc)
            .ToList();
    }

    public async Task<SmsTransactionDraft?> GetByFingerprintAsync(string fingerprint)
    {
        if (string.IsNullOrWhiteSpace(fingerprint))
            return null;

        await _database.InitializeAsync();
        return await _database.Connection.Table<SmsTransactionDraft>()
            .FirstOrDefaultAsync(d => d.Fingerprint == fingerprint);
    }

    public async Task<bool> ExistsByFingerprintAsync(string fingerprint)
    {
        return await GetByFingerprintAsync(fingerprint) != null;
    }

    public async Task<int> InsertAsync(SmsTransactionDraft draft)
    {
        await _database.InitializeAsync();
        await InsertLock.WaitAsync();
        try
        {
            return await _database.Connection.InsertAsync(draft);
        }
        finally
        {
            InsertLock.Release();
        }
    }

    public async Task<int> InsertNewDraftsAsync(IEnumerable<SmsTransactionDraft> drafts)
    {
        await _database.InitializeAsync();
        await InsertLock.WaitAsync();
        try
        {
            var knownDrafts = await _database.Connection.Table<SmsTransactionDraft>().ToListAsync();
            var toInsert = new List<SmsTransactionDraft>();

            foreach (var draft in drafts)
            {
                if (string.IsNullOrWhiteSpace(draft.Fingerprint))
                    continue;

                if (knownDrafts.Any(existing => IsDuplicateDraft(existing, draft)))
                    continue;

                knownDrafts.Add(draft);
                toInsert.Add(draft);
            }

            if (toInsert.Count == 0)
                return 0;

            return await _database.Connection.InsertAllAsync(toInsert);
        }
        finally
        {
            InsertLock.Release();
        }
    }

    private static bool IsDuplicateDraft(SmsTransactionDraft existing, SmsTransactionDraft candidate)
    {
        if (string.Equals(existing.Fingerprint, candidate.Fingerprint, StringComparison.Ordinal))
            return true;

        var timeDiff = (existing.TransactionDateUtc - candidate.TransactionDateUtc).Duration();

        // Same SMS captured via BroadcastReceiver (SMSC timestamp) vs Inbox (device timestamp) can cross a 5s bucket boundary
        // or carry a trailing carrier PDU tag (e.g., "*/=zjYVhQ") stripped when written to Inbox.
        if (timeDiff <= TimeSpan.FromSeconds(60))
        {
            var existingMsg = Services.BankSmsParser.NormalizeSmsBody(existing.RawMessage);
            var candidateMsg = Services.BankSmsParser.NormalizeSmsBody(candidate.RawMessage);

            if (string.Equals(existingMsg, candidateMsg, StringComparison.OrdinalIgnoreCase))
                return true;

            bool noConflictingRef = string.IsNullOrWhiteSpace(existing.Reference) ||
                                    string.IsNullOrWhiteSpace(candidate.Reference) ||
                                    string.Equals(existing.Reference, candidate.Reference, StringComparison.OrdinalIgnoreCase);

            if (noConflictingRef &&
                existing.Amount == candidate.Amount &&
                existingMsg.Length >= 40 &&
                candidateMsg.Length >= 40 &&
                string.Equals(existingMsg[..40], candidateMsg[..40], StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        // Same bank/UPI reference & amount within 24h guarantees it is the same debit alert
        if (!string.IsNullOrWhiteSpace(existing.Reference) &&
            existing.Reference.Length >= 6 &&
            string.Equals(existing.Reference, candidate.Reference, StringComparison.OrdinalIgnoreCase) &&
            existing.Amount == candidate.Amount &&
            timeDiff <= TimeSpan.FromHours(24))
        {
            return true;
        }

        return false;
    }

    public async Task<int> UpdateAsync(SmsTransactionDraft draft)
    {
        await _database.InitializeAsync();
        return await _database.Connection.UpdateAsync(draft);
    }

    public async Task<int> ClearAllAsync()
    {
        await _database.InitializeAsync();
        return await _database.Connection.DeleteAllAsync<SmsTransactionDraft>();
    }
}
