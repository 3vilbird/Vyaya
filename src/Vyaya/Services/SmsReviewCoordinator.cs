using Vyaya.Data;
using Vyaya.Models;

namespace Vyaya.Services;

/// <summary>
/// Shared local storage &amp; ledger-approval coordinator for pending bank SMS drafts.
/// </summary>
public class SmsReviewCoordinator
{
    private readonly ISmsDraftRepository _draftRepository;
    private readonly IExpenseRepository _expenseRepository;
    private readonly ICategoryRepository _categoryRepository;

    public SmsReviewCoordinator(
        ISmsDraftRepository draftRepository,
        IExpenseRepository expenseRepository,
        ICategoryRepository categoryRepository)
    {
        _draftRepository = draftRepository;
        _expenseRepository = expenseRepository;
        _categoryRepository = categoryRepository;
    }

    public Task<List<SmsTransactionDraft>> GetPendingDraftsAsync() => _draftRepository.GetPendingAsync();

    public Task<int> GetPendingCountAsync() => _draftRepository.GetPendingCountAsync();

    public Task<int> GetDismissedCountAsync() => _draftRepository.GetDismissedCountAsync();

    public Task<int> RestoreDismissedDraftsAsync() => _draftRepository.RestoreDismissedAsync();

    public Task<int> SaveParsedDraftsAsync(IEnumerable<SmsTransactionDraft> drafts) =>
        _draftRepository.InsertNewDraftsAsync(drafts);

    public async Task<Dictionary<string, Category>> GetCategoryMapAsync()
    {
        var categories = await _categoryRepository.GetAllAsync();
        return categories.ToDictionary(c => c.Name, c => c, StringComparer.OrdinalIgnoreCase);
    }

    public async Task<Expense> ApproveDraftAsync(SmsTransactionDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);

        var utcDate = draft.TransactionDateUtc.Kind == DateTimeKind.Utc
            ? draft.TransactionDateUtc
            : draft.TransactionDateUtc.ToUniversalTime();

        var expense = new Expense
        {
            Id = Guid.NewGuid(),
            CreatedAtUtc = DateTime.UtcNow,
            ExpenseDateUtc = utcDate,
            CompletedAtUtc = utcDate,
            Amount = draft.Amount,
            Currency = "INR",
            MerchantName = string.IsNullOrWhiteSpace(draft.MerchantName) ? draft.DisplayTitle : draft.MerchantName.Trim(),
            Category = string.IsNullOrWhiteSpace(draft.Category) ? "Other" : draft.Category.Trim(),
            Note = string.IsNullOrWhiteSpace(draft.Note) ? null : draft.Note.Trim(),
            UpiTransactionNote = draft.RawMessage,
            EntryType = ExpenseEntryType.Manual,
            PaymentMethod = draft.PaymentMethod,
            Status = ExpenseStatus.Recorded,
            PaymentReference = string.IsNullOrWhiteSpace(draft.Reference) ? null : draft.Reference.Trim()
        };

        await _expenseRepository.InsertAsync(expense);

        draft.ReviewStatus = SmsDraftReviewStatus.Approved;
        draft.ApprovedExpenseId = expense.Id;
        await _draftRepository.UpdateAsync(draft);

        return expense;
    }

    public async Task DismissDraftAsync(SmsTransactionDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        draft.ReviewStatus = SmsDraftReviewStatus.Dismissed;
        await _draftRepository.UpdateAsync(draft);
    }
}
