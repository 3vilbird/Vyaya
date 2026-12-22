using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Vyaya.Models;
using Vyaya.Services;

namespace Vyaya.ViewModels;

public partial class SmsReviewViewModel : BaseViewModel
{
    private readonly ISmsReaderService _smsReaderService;
    private readonly ICategoryService _categoryService;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);

    private List<Category> _allCategories = new();

    public ItemPriceEntryViewModel PriceEntry { get; }

    [ObservableProperty]
    private bool _isScanning;

    [ObservableProperty]
    private bool _isAutoCaptureEnabled;

    [ObservableProperty]
    private bool _isAutoScanOnOpenEnabled;

    [ObservableProperty]
    private string _statusBannerText = string.Empty;

    [ObservableProperty]
    private bool _hasStatusBanner;

    [ObservableProperty]
    private bool _isEditModalOpen;

    [ObservableProperty]
    private SmsTransactionDraft? _editingDraft;

    [ObservableProperty]
    private string _editAmountText = string.Empty;

    [ObservableProperty]
    private string _editMerchantName = string.Empty;

    [ObservableProperty]
    private string _editNote = string.Empty;

    [ObservableProperty]
    private PaymentMethod _editPaymentMethod = PaymentMethod.Upi;

    [ObservableProperty]
    private DateTime _editDate = DateTime.Today;

    [ObservableProperty]
    private TimeSpan _editTime = DateTime.Now.TimeOfDay;

    [ObservableProperty]
    private Category? _editSelectedCategory;

    private const string XiaomiHintDismissedPrefKey = "SmsXiaomiSetupDismissed";

    [ObservableProperty]
    private string _categorySearchQuery = string.Empty;

    [ObservableProperty]
    private bool _showBackgroundSetupHelper;

    [ObservableProperty]
    private int _dismissedCount;

    public ObservableCollection<SmsTransactionDraft> PendingDrafts { get; } = new();
    public ObservableCollection<Category> FilteredCategories { get; } = new();
    public List<PaymentMethod> AvailablePaymentMethods { get; } = Enum.GetValues<PaymentMethod>().ToList();

    public SmsReviewViewModel(
        ISmsReaderService smsReaderService,
        ICategoryService categoryService,
        IPriceTrackingService priceTrackingService)
    {
        _smsReaderService = smsReaderService;
        _categoryService = categoryService;
        PriceEntry = new ItemPriceEntryViewModel(priceTrackingService, showUseTotalButton: false);
        Title = "SMS Expense Review";

        _isAutoCaptureEnabled = _smsReaderService.IsAutoCaptureEnabled;
        _isAutoScanOnOpenEnabled = _smsReaderService.IsAutoScanOnOpenEnabled;
        _smsReaderService.DraftsChanged += OnDraftsChanged;
        UpdateBackgroundHelperVisibility();
    }

    async partial void OnIsAutoCaptureEnabledChanged(bool value)
    {
        if (value && _smsReaderService.IsSupported)
        {
            bool granted = await EnsureSmsPermissionWithDisclosureAsync();
            if (!granted)
            {
                _isAutoCaptureEnabled = false;
                OnPropertyChanged(nameof(IsAutoCaptureEnabled));
                _smsReaderService.IsAutoCaptureEnabled = false;
                UpdateBackgroundHelperVisibility();
                return;
            }
        }

        _smsReaderService.IsAutoCaptureEnabled = value;
        UpdateBackgroundHelperVisibility();
    }

    async partial void OnIsAutoScanOnOpenEnabledChanged(bool value)
    {
        if (value && _smsReaderService.IsSupported)
        {
            bool granted = await EnsureSmsPermissionWithDisclosureAsync();
            if (!granted)
            {
                _isAutoScanOnOpenEnabled = false;
                OnPropertyChanged(nameof(IsAutoScanOnOpenEnabled));
                _smsReaderService.IsAutoScanOnOpenEnabled = false;
                return;
            }
        }

        _smsReaderService.IsAutoScanOnOpenEnabled = value;
    }

    partial void OnCategorySearchQueryChanged(string value)
    {
        FilterCategories();
    }

    partial void OnEditMerchantNameChanged(string value)
    {
        PriceEntry.SyncSuggestedStoreName(value);
    }

    [RelayCommand]
    public async Task LoadDraftsAsync()
    {
        if (IsBusy)
            return;

        IsBusy = true;
        ClearError();

        try
        {
            if (_allCategories.Count == 0)
            {
                _allCategories = await _categoryService.GetCategoriesAsync();
                FilterCategories();
            }

            await RefreshPendingListAsync();
        }
        catch (Exception ex)
        {
            SetError($"Failed to load SMS drafts: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task ScanSmsAsync()
    {
        if (IsScanning)
            return;

        ClearError();

        if (!_smsReaderService.IsSupported)
        {
            ShowStatus("SMS scanning is supported on Android devices.");
            return;
        }

        bool granted = await EnsureSmsPermissionWithDisclosureAsync();
        if (!granted)
        {
            SetError("SMS permission was denied. Grant SMS access to scan bank alerts, or add expenses manually.");
            return;
        }

        IsScanning = true;
        ShowStatus("Scanning recent SMS messages on-device...");

        try
        {
            var summary = await _smsReaderService.ScanInboxAsync(daysBack: 30);
            await RefreshPendingListAsync();

            if (summary.NewDraftsAdded > 0)
            {
                ShowStatus($"Scanned {summary.TotalMessagesScanned} SMS — added {summary.NewDraftsAdded} new bank deduction(s) for review.");
            }
            else if (DismissedCount > 0)
            {
                ShowStatus($"Scanned {summary.TotalMessagesScanned} SMS — 0 new alerts ({DismissedCount} previously dismissed).");
            }
            else
            {
                ShowStatus($"Scanned {summary.TotalMessagesScanned} SMS — no new bank deductions found.");
            }
        }
        catch (Exception ex)
        {
            SetError($"SMS scan failed: {ex.Message}");
        }
        finally
        {
            IsScanning = false;
        }
    }

    [RelayCommand]
    public void OpenEditModal(SmsTransactionDraft? draft)
    {
        if (draft == null)
            return;

        EditingDraft = draft;
        EditAmountText = draft.Amount.ToString("0.##", CultureInfo.InvariantCulture);
        EditMerchantName = draft.MerchantName ?? draft.DisplayTitle;
        EditNote = draft.Note ?? string.Empty;
        EditPaymentMethod = draft.PaymentMethod;

        var local = draft.EffectiveDateLocal;
        EditDate = local.Date;
        EditTime = local.TimeOfDay;

        CategorySearchQuery = string.Empty;
        FilterCategories();
        EditSelectedCategory = _allCategories.FirstOrDefault(c =>
            string.Equals(c.Name, draft.Category, StringComparison.OrdinalIgnoreCase))
            ?? _allCategories.FirstOrDefault(c => c.Name.Equals("Other", StringComparison.OrdinalIgnoreCase))
            ?? _allCategories.FirstOrDefault();

        PriceEntry.Reset(EditMerchantName);
        IsEditModalOpen = true;
    }

    [RelayCommand]
    public void CloseEditModal()
    {
        IsEditModalOpen = false;
        EditingDraft = null;
        PriceEntry.Reset();
    }

    [RelayCommand]
    public void SelectEditCategory(Category? category)
    {
        if (category != null)
        {
            EditSelectedCategory = category;
        }
    }

    [RelayCommand]
    public void SelectEditPaymentMethod(PaymentMethod method)
    {
        EditPaymentMethod = method;
    }

    [RelayCommand]
    public async Task SaveEditedAndApproveAsync()
    {
        if (EditingDraft == null)
            return;

        if (!decimal.TryParse(EditAmountText.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) || amount <= 0)
        {
            SetError("Please enter a valid amount greater than 0.");
            return;
        }

        if (!PriceEntry.TryCommitPendingDraft(out var itemError))
        {
            SetError(itemError ?? "Please complete or clear the item price entry.");
            return;
        }

        if (PriceEntry.StagedItems.Count > 0 &&
            string.IsNullOrWhiteSpace(PriceEntry.StoreName) &&
            string.IsNullOrWhiteSpace(EditMerchantName))
        {
            SetError("Enter a store name for the tracked item prices.");
            return;
        }

        ClearError();

        EditingDraft.Amount = amount;
        EditingDraft.MerchantName = string.IsNullOrWhiteSpace(EditMerchantName)
            ? EditingDraft.DisplayTitle
            : EditMerchantName.Trim();
        EditingDraft.Note = string.IsNullOrWhiteSpace(EditNote) ? null : EditNote.Trim();
        EditingDraft.PaymentMethod = EditPaymentMethod;
        EditingDraft.Category = EditSelectedCategory?.Name ?? "Other";

        var localDateTime = DateTime.SpecifyKind(EditDate.Date.Add(EditTime), DateTimeKind.Local);
        EditingDraft.TransactionDateUtc = localDateTime.ToUniversalTime();

        var approved = EditingDraft;
        var saved = await ApproveDraftInternalAsync(approved);
        if (saved != null && PriceEntry.StagedItems.Count > 0)
        {
            try
            {
                var (inserted, updated) = await PriceEntry.SaveAllAsync(saved.MerchantName, saved.Category, saved.Id);
                int totalItems = inserted + updated;
                if (totalItems > 0)
                {
                    ShowStatus($"✅ Added {saved.FormattedAmount} ({saved.DisplayTitle}) & saved {totalItems} item price(s).");
                }
            }
            catch (Exception ex)
            {
                SetError($"Expense saved, but failed to save item prices: {ex.Message}");
            }
        }

        IsEditModalOpen = false;
        EditingDraft = null;
        PriceEntry.Reset();
    }

    [RelayCommand]
    public async Task QuickApproveAsync(SmsTransactionDraft? draft)
    {
        if (draft == null)
            return;

        await ApproveDraftInternalAsync(draft);
    }

    [RelayCommand]
    public async Task DismissDraftAsync(SmsTransactionDraft? draft)
    {
        if (draft == null)
            return;

        try
        {
            await _smsReaderService.DismissDraftAsync(draft);
            PendingDrafts.Remove(draft);
            ShowStatus($"Ignored alert from {draft.DisplayTitle}.");
        }
        catch (Exception ex)
        {
            SetError($"Could not dismiss item: {ex.Message}");
        }
    }

    private async Task<Expense?> ApproveDraftInternalAsync(SmsTransactionDraft draft)
    {
        try
        {
            var saved = await _smsReaderService.ApproveDraftAsync(draft);
            PendingDrafts.Remove(draft);
            ShowStatus($"✅ Added {saved.FormattedAmount} ({saved.DisplayTitle}) to {saved.EffectiveDateLocal:MMMM yyyy} ledger.");

            try
            {
                HapticFeedback.Default.Perform(HapticFeedbackType.LongPress);
            }
            catch { }
            return saved;
        }
        catch (Exception ex)
        {
            SetError($"Failed to add to ledger: {ex.Message}");
            return null;
        }
    }

    private async Task<bool> EnsureSmsPermissionWithDisclosureAsync()
    {
        if (await _smsReaderService.HasPermissionAsync())
            return true;

        if (Shell.Current != null)
        {
            bool proceed = await Shell.Current.DisplayAlertAsync(
                "Bank SMS Permission (100% Offline)",
                "Vyaya reads bank and UPI debit SMS strictly on this device to create reviewable expense drafts. Your messages are never uploaded or shared.\n\nAllow SMS access to detect money deductions?",
                "Allow",
                "Not Now");

            if (!proceed)
                return false;
        }

        return await _smsReaderService.RequestPermissionAsync();
    }

    private async Task RefreshPendingListAsync()
    {
        await _refreshLock.WaitAsync();
        try
        {
            var drafts = await _smsReaderService.GetPendingDraftsAsync();
            PendingDrafts.Clear();
            foreach (var draft in drafts)
            {
                PendingDrafts.Add(draft);
            }

            DismissedCount = await _smsReaderService.GetDismissedCountAsync();
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    [RelayCommand]
    public async Task RestoreDismissedAsync()
    {
        ClearError();
        int restored = await _smsReaderService.RestoreDismissedDraftsAsync();
        await RefreshPendingListAsync();
        ShowStatus(restored > 0
            ? $"Restored {restored} dismissed SMS deduction(s) back to review."
            : "No dismissed SMS alerts to restore.");
    }

    private void FilterCategories()
    {
        FilteredCategories.Clear();
        var term = CategorySearchQuery?.Trim().ToLowerInvariant() ?? string.Empty;

        var matches = string.IsNullOrEmpty(term)
            ? _allCategories
            : _allCategories.Where(c =>
                c.Name.ToLowerInvariant().Contains(term) ||
                (!string.IsNullOrEmpty(c.Keywords) && c.Keywords.ToLowerInvariant().Contains(term)));

        foreach (var cat in matches)
        {
            FilteredCategories.Add(cat);
        }
    }

    [RelayCommand]
    public async Task OpenAutostartSettingsAsync()
    {
        await _smsReaderService.OpenAutostartSettingsAsync();
    }

    [RelayCommand]
    public async Task OpenBadgeSettingsAsync()
    {
        await _smsReaderService.OpenNotificationBadgeSettingsAsync();
    }

    [RelayCommand]
    public void DismissBackgroundSetupHelper()
    {
        try
        {
            Preferences.Default.Set(XiaomiHintDismissedPrefKey, true);
        }
        catch { }

        ShowBackgroundSetupHelper = false;
    }

    private void UpdateBackgroundHelperVisibility()
    {
        bool dismissed = false;
        try
        {
            dismissed = Preferences.Default.Get(XiaomiHintDismissedPrefKey, false);
        }
        catch { }

        ShowBackgroundSetupHelper = _smsReaderService.IsBackgroundSetupRecommended && IsAutoCaptureEnabled && !dismissed;
    }

    private void ShowStatus(string message)
    {
        StatusBannerText = message;
        HasStatusBanner = !string.IsNullOrWhiteSpace(message);
    }

    private async void OnDraftsChanged(object? sender, EventArgs e)
    {
        try
        {
            if (MainThread.IsMainThread)
                await RefreshPendingListAsync();
            else
                await MainThread.InvokeOnMainThreadAsync(RefreshPendingListAsync);
        }
        catch { }
    }
}
