using Vyaya.Models;

namespace Vyaya.Data;

public interface ISmsDraftRepository
{
    Task<List<SmsTransactionDraft>> GetPendingAsync();
    Task<int> GetPendingCountAsync();
    Task<int> GetDismissedCountAsync();
    Task<int> RestoreDismissedAsync();
    Task<SmsTransactionDraft?> GetByFingerprintAsync(string fingerprint);
    Task<bool> ExistsByFingerprintAsync(string fingerprint);
    Task<int> InsertAsync(SmsTransactionDraft draft);
    Task<int> InsertNewDraftsAsync(IEnumerable<SmsTransactionDraft> drafts);
    Task<int> UpdateAsync(SmsTransactionDraft draft);
    Task<int> ClearAllAsync();
}
