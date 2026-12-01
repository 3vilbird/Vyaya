using Vyaya.Models;

namespace Vyaya.Data;

public class SmsDraftRepository : ISmsDraftRepository
{
    private readonly AppDatabase _database;

    public SmsDraftRepository(AppDatabase database)
    {
        _database = database;
    }

    public async Task<List<SmsTransactionDraft>> GetPendingAsync()
    {
        await _database.InitializeAsync();
        var pending = await _database.Connection.Table<SmsTransactionDraft>()
            .Where(d => d.ReviewStatus == SmsDraftReviewStatus.Pending)
            .ToListAsync();

        return pending
            .OrderByDescending(d => d.TransactionDateUtc)
            .ToList();
    }

    public async Task<int> GetPendingCountAsync()
    {
        await _database.InitializeAsync();
        return await _database.Connection.Table<SmsTransactionDraft>()
            .Where(d => d.ReviewStatus == SmsDraftReviewStatus.Pending)
            .CountAsync();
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
        return await _database.Connection.InsertAsync(draft);
    }

    public async Task<int> InsertNewDraftsAsync(IEnumerable<SmsTransactionDraft> drafts)
    {
        await _database.InitializeAsync();
        var existingFingerprints = new HashSet<string>(
            (await _database.Connection.Table<SmsTransactionDraft>().ToListAsync()).Select(d => d.Fingerprint),
            StringComparer.Ordinal);

        var toInsert = new List<SmsTransactionDraft>();
        foreach (var draft in drafts)
        {
            if (string.IsNullOrWhiteSpace(draft.Fingerprint) || existingFingerprints.Contains(draft.Fingerprint))
                continue;

            existingFingerprints.Add(draft.Fingerprint);
            toInsert.Add(draft);
        }

        if (toInsert.Count == 0)
            return 0;

        return await _database.Connection.InsertAllAsync(toInsert);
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
