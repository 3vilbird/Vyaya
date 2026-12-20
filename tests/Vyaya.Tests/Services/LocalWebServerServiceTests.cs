using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Vyaya.Data;
using Vyaya.Models;
using Vyaya.Services;
using Xunit;

namespace Vyaya.Tests.Services;

public class LocalWebServerServiceTests : IAsyncLifetime
{
    private readonly string _dbPath;
    private readonly AppDatabase _database;
    private readonly ExpenseRepository _expenseRepo;
    private readonly CategoryRepository _categoryRepo;
    private readonly SmsDraftRepository _smsDraftRepo;
    private readonly ExpenseService _expenseService;
    private readonly CategoryService _categoryService;
    private readonly ExpenseReportService _reportService;
    private readonly CsvImportService _csvImportService;
    private readonly ExportService _exportService;
    private readonly FakeSmsReaderService _smsReaderService;
    private readonly LocalWebServerService _server;
    private readonly CookieContainer _cookies = new();
    private readonly HttpClient _client;
    private int _dataChangedCount;
    private string _baseUrl = string.Empty;
    private string _pin = string.Empty;

    public LocalWebServerServiceTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"vyaya_web_test_{Guid.NewGuid():N}.db3");
        _database = new AppDatabase(_dbPath);
        _expenseRepo = new ExpenseRepository(_database);
        _categoryRepo = new CategoryRepository(_database);
        _smsDraftRepo = new SmsDraftRepository(_database);
        _expenseService = new ExpenseService(_expenseRepo);
        _categoryService = new CategoryService(_categoryRepo);
        _reportService = new ExpenseReportService(_expenseRepo, _categoryRepo);
        _csvImportService = new CsvImportService(_expenseRepo, _categoryRepo);
        _exportService = new ExportService();
        _smsReaderService = new FakeSmsReaderService(_smsDraftRepo, _expenseRepo);

        _server = new LocalWebServerService(
            _expenseService,
            _categoryService,
            _reportService,
            _csvImportService,
            _exportService,
            _smsReaderService,
            assetLoader: name => Task.FromResult<string?>(name == "index.html" ? "<!doctype html><title>Vyaya Test</title>" : null),
            localIpProvider: () => "127.0.0.1");

        _server.DataChanged += (_, _) => Interlocked.Increment(ref _dataChangedCount);

        var handler = new HttpClientHandler
        {
            CookieContainer = _cookies,
            UseCookies = true
        };
        _client = new HttpClient(handler);
    }

    public async Task InitializeAsync()
    {
        await _database.InitializeAsync();
        var status = await _server.StartAsync(port: 0);
        Assert.True(status.IsRunning);
        Assert.NotNull(status.Url);
        Assert.NotNull(status.PinCode);
        Assert.Equal(6, status.PinCode!.Length);

        _baseUrl = status.Url!;
        _pin = status.PinCode!;
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _server.StopAsync();
        try
        {
            if (File.Exists(_dbPath)) File.Delete(_dbPath);
            if (File.Exists(_dbPath + "-wal")) File.Delete(_dbPath + "-wal");
            if (File.Exists(_dbPath + "-shm")) File.Delete(_dbPath + "-shm");
        }
        catch { }
    }

    private async Task<LoginResponseDto> LoginAsync(HttpClient? client = null, string? pin = null)
    {
        var http = client ?? _client;
        var payload = JsonSerializer.Serialize(new LoginRequestDto(pin ?? _pin), LocalWebJsonContext.Default.LoginRequestDto);
        var resp = await http.PostAsync($"{_baseUrl}/api/auth/login", new StringContent(payload, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);

        Assert.True(resp.Headers.TryGetValues("Set-Cookie", out var setCookies));
        var cookieHeader = string.Join(";", setCookies);
        Assert.Contains("HttpOnly", cookieHeader, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("SameSite=Strict", cookieHeader, StringComparison.OrdinalIgnoreCase);

        var json = await resp.Content.ReadAsStringAsync();
        var login = JsonSerializer.Deserialize(json, LocalWebJsonContext.Default.LoginResponseDto);
        Assert.NotNull(login);
        Assert.True(login!.Authenticated);
        Assert.False(string.IsNullOrWhiteSpace(login.Token));
        return login;
    }

    [Fact]
    public async Task StaticIndex_AndHealth_ArePublic_AndIncludeSecurityHeaders()
    {
        var indexResp = await _client.GetAsync($"{_baseUrl}/");
        Assert.Equal(HttpStatusCode.OK, indexResp.StatusCode);
        Assert.Contains("Vyaya Test", await indexResp.Content.ReadAsStringAsync());
        Assert.Equal("nosniff", indexResp.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", indexResp.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal("no-referrer", indexResp.Headers.GetValues("Referrer-Policy").Single());
        Assert.Equal("no-store", indexResp.Headers.GetValues("Cache-Control").Single());

        var healthResp = await _client.GetAsync($"{_baseUrl}/api/health");
        Assert.Equal(HttpStatusCode.OK, healthResp.StatusCode);
        var health = JsonSerializer.Deserialize(await healthResp.Content.ReadAsStringAsync(), LocalWebJsonContext.Default.HealthResponseDto);
        Assert.NotNull(health);
        Assert.Equal("ok", health!.Status);
        Assert.Equal("Vyaya", health.App);
    }

    [Fact]
    public async Task ProtectedEndpoints_RequireAuth_AndSupportBearerAndHeaderTokens()
    {
        var unauth = await _client.GetAsync($"{_baseUrl}/api/expenses");
        Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);

        var statusBefore = JsonSerializer.Deserialize(
            await _client.GetStringAsync($"{_baseUrl}/api/auth/status"),
            LocalWebJsonContext.Default.AuthStatusResponseDto);
        Assert.False(statusBefore!.Authenticated);

        // Login with cookie-less client to verify Bearer & X-Vyaya-Token
        using var tokenClient = new HttpClient(new HttpClientHandler { UseCookies = false });
        var login = await LoginAsync(tokenClient);

        using var bearerReq = new HttpRequestMessage(HttpMethod.Get, $"{_baseUrl}/api/expenses");
        bearerReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", login.Token);
        var bearerResp = await tokenClient.SendAsync(bearerReq);
        Assert.Equal(HttpStatusCode.OK, bearerResp.StatusCode);

        using var headerReq = new HttpRequestMessage(HttpMethod.Get, $"{_baseUrl}/api/expenses");
        headerReq.Headers.Add("X-Vyaya-Token", login.Token);
        var headerResp = await tokenClient.SendAsync(headerReq);
        Assert.Equal(HttpStatusCode.OK, headerResp.StatusCode);
    }

    [Fact]
    public async Task Login_LocksOutAfterFiveInvalidAttempts_AndReturnsRetryAfter()
    {
        var wrongPin = _pin == "000000" ? "999999" : "000000";
        var payload = JsonSerializer.Serialize(new LoginRequestDto(wrongPin), LocalWebJsonContext.Default.LoginRequestDto);

        for (int i = 0; i < 5; i++)
        {
            var resp = await _client.PostAsync($"{_baseUrl}/api/auth/login", new StringContent(payload, Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
        }

        // 6th attempt even with valid PIN should be throttled (429 Too Many Requests)
        var validPayload = JsonSerializer.Serialize(new LoginRequestDto(_pin), LocalWebJsonContext.Default.LoginRequestDto);
        var lockedResp = await _client.PostAsync($"{_baseUrl}/api/auth/login", new StringContent(validPayload, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.TooManyRequests, lockedResp.StatusCode);
        Assert.True(lockedResp.Headers.Contains("Retry-After"));
    }

    [Fact]
    public async Task ExpensesCrud_FullLifecycle_AndFilters_WorkEndToEnd()
    {
        await LoginAsync();
        var today = new DateTime(DateTime.Now.Year, DateTime.Now.Month, 5, 12, 0, 0);

        // Create
        var createDto = new CreateExpenseRequestDto(450.50m, "ABC Vegetables", "Groceries", "Upi", "Fresh veggies", today, "Paid", "abc@upi", "REF-123");
        var createResp = await _client.PostAsync(
            $"{_baseUrl}/api/expenses",
            new StringContent(JsonSerializer.Serialize(createDto, LocalWebJsonContext.Default.CreateExpenseRequestDto), Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        var created = JsonSerializer.Deserialize(await createResp.Content.ReadAsStringAsync(), LocalWebJsonContext.Default.ExpenseDto)!;
        Assert.Equal(450.50m, created.Amount);
        Assert.Equal("ABC Vegetables", created.MerchantName);
        Assert.Equal("Groceries", created.Category);
        Assert.Equal("Upi", created.PaymentMethod);
        Assert.Equal("Paid", created.Status);
        Assert.Equal(1, _dataChangedCount);

        // Invalid create (zero amount) -> 400
        var badCreate = new CreateExpenseRequestDto(0m, "Bad", "Other", "Cash", null, today, null, null, null);
        var badResp = await _client.PostAsync(
            $"{_baseUrl}/api/expenses",
            new StringContent(JsonSerializer.Serialize(badCreate, LocalWebJsonContext.Default.CreateExpenseRequestDto), Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, badResp.StatusCode);

        // List + search + filter
        var listJson = await _client.GetStringAsync($"{_baseUrl}/api/expenses?q=vegetables&category=Groceries&method=Upi&status=Paid");
        var list = JsonSerializer.Deserialize(listJson, LocalWebJsonContext.Default.ListExpenseDto)!;
        Assert.Single(list);
        Assert.Equal(created.Id, list[0].Id);

        // Get by ID + invalid ID + missing ID
        var getOne = JsonSerializer.Deserialize(
            await _client.GetStringAsync($"{_baseUrl}/api/expenses/{created.Id}"),
            LocalWebJsonContext.Default.ExpenseDto)!;
        Assert.Equal("REF-123", getOne.PaymentReference);

        Assert.Equal(HttpStatusCode.BadRequest, (await _client.GetAsync($"{_baseUrl}/api/expenses/not-a-guid")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"{_baseUrl}/api/expenses/{Guid.NewGuid()}")).StatusCode);

        // Update (PUT)
        var updateDto = new UpdateExpenseRequestDto(500m, "ABC Organics", "Vegetables", "Cash", "Updated note", today, "Recorded", null, "REF-123");
        var updateResp = await _client.PutAsync(
            $"{_baseUrl}/api/expenses/{created.Id}",
            new StringContent(JsonSerializer.Serialize(updateDto, LocalWebJsonContext.Default.UpdateExpenseRequestDto), Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, updateResp.StatusCode);
        var updated = JsonSerializer.Deserialize(await updateResp.Content.ReadAsStringAsync(), LocalWebJsonContext.Default.ExpenseDto)!;
        Assert.Equal(500m, updated.Amount);
        Assert.Equal("ABC Organics", updated.MerchantName);
        Assert.Equal("Recorded", updated.Status);
        Assert.Equal(2, _dataChangedCount);

        // Patch status
        var patchDto = new UpdateExpenseStatusRequestDto("Paid", "REF-456");
        using var patchReq = new HttpRequestMessage(HttpMethod.Patch, $"{_baseUrl}/api/expenses/{created.Id}/status")
        {
            Content = new StringContent(JsonSerializer.Serialize(patchDto, LocalWebJsonContext.Default.UpdateExpenseStatusRequestDto), Encoding.UTF8, "application/json")
        };
        var patchResp = await _client.SendAsync(patchReq);
        Assert.Equal(HttpStatusCode.OK, patchResp.StatusCode);
        var patched = JsonSerializer.Deserialize(await patchResp.Content.ReadAsStringAsync(), LocalWebJsonContext.Default.ExpenseDto)!;
        Assert.Equal("Paid", patched.Status);
        Assert.Equal("REF-456", patched.PaymentReference);
        Assert.Equal(3, _dataChangedCount);

        // Delete
        var delResp = await _client.DeleteAsync($"{_baseUrl}/api/expenses/{created.Id}");
        Assert.Equal(HttpStatusCode.OK, delResp.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"{_baseUrl}/api/expenses/{created.Id}")).StatusCode);
        Assert.Equal(4, _dataChangedCount);
    }

    [Fact]
    public async Task Categories_Search_Create_AndRejectDuplicate()
    {
        await LoginAsync();

        var searchJson = await _client.GetStringAsync($"{_baseUrl}/api/categories?q=trav");
        var matches = JsonSerializer.Deserialize(searchJson, LocalWebJsonContext.Default.ListCategoryDto)!;
        Assert.Contains(matches, c => c.Name == "Travel");

        var createDto = new CreateCategoryRequestDto("Pets", "🐶", "#34C759");
        var createResp = await _client.PostAsync(
            $"{_baseUrl}/api/categories",
            new StringContent(JsonSerializer.Serialize(createDto, LocalWebJsonContext.Default.CreateCategoryRequestDto), Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);

        var dupResp = await _client.PostAsync(
            $"{_baseUrl}/api/categories",
            new StringContent(JsonSerializer.Serialize(createDto, LocalWebJsonContext.Default.CreateCategoryRequestDto), Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Conflict, dupResp.StatusCode);
    }

    [Fact]
    public async Task Summary_MonthlyAndAnnual_IncludeOnlyPaidAndRecorded()
    {
        await LoginAsync();
        int year = 2026;
        int month = 4;

        await _expenseRepo.InsertAsync(new Expense { Id = Guid.NewGuid(), Amount = 1000m, Category = "Food", PaymentMethod = PaymentMethod.Upi, Status = ExpenseStatus.Paid, ExpenseDateUtc = new DateTime(year, month, 10, 10, 0, 0, DateTimeKind.Utc), CreatedAtUtc = DateTime.UtcNow });
        await _expenseRepo.InsertAsync(new Expense { Id = Guid.NewGuid(), Amount = 500m, Category = "Travel", PaymentMethod = PaymentMethod.Cash, Status = ExpenseStatus.Recorded, ExpenseDateUtc = new DateTime(year, month, 11, 10, 0, 0, DateTimeKind.Utc), CreatedAtUtc = DateTime.UtcNow });
        await _expenseRepo.InsertAsync(new Expense { Id = Guid.NewGuid(), Amount = 999m, Category = "Shopping", PaymentMethod = PaymentMethod.Upi, Status = ExpenseStatus.Pending, ExpenseDateUtc = new DateTime(year, month, 12, 10, 0, 0, DateTimeKind.Utc), CreatedAtUtc = DateTime.UtcNow });
        await _expenseRepo.InsertAsync(new Expense { Id = Guid.NewGuid(), Amount = 888m, Category = "Bills", PaymentMethod = PaymentMethod.CreditCard, Status = ExpenseStatus.Failed, ExpenseDateUtc = new DateTime(year, month, 13, 10, 0, 0, DateTimeKind.Utc), CreatedAtUtc = DateTime.UtcNow });

        var monthly = JsonSerializer.Deserialize(
            await _client.GetStringAsync($"{_baseUrl}/api/summary?year={year}&month={month}"),
            LocalWebJsonContext.Default.MonthlySummaryDto)!;
        Assert.Equal(1500m, monthly.TotalAmount);
        Assert.Equal(2, monthly.TransactionCount);
        Assert.Equal(750m, monthly.AverageAmount);
        Assert.Equal(2, monthly.CategoryTotals.Count);

        var annual = JsonSerializer.Deserialize(
            await _client.GetStringAsync($"{_baseUrl}/api/summary/annual?year={year}"),
            LocalWebJsonContext.Default.ListMonthlySummaryDto)!;
        Assert.Equal(12, annual.Count);
        Assert.Equal(1500m, annual[month - 1].TotalAmount);
    }

    [Fact]
    public async Task SmsReviewFlow_Pending_ApproveWithEdits_Dismiss_Restore_AndScan()
    {
        await LoginAsync();

        var draft1 = new SmsTransactionDraft
        {
            Id = Guid.NewGuid(),
            Amount = 2047m,
            MerchantName = "Swiggy",
            Category = "Food",
            PaymentMethod = PaymentMethod.Upi,
            TransactionDateUtc = DateTime.UtcNow,
            RawMessage = "Rs. 2047 debited from A/c XX1234 to Swiggy",
            Fingerprint = "fp-swiggy-1",
            ReviewStatus = SmsDraftReviewStatus.Pending,
            CreatedAtUtc = DateTime.UtcNow
        };
        var draft2 = new SmsTransactionDraft
        {
            Id = Guid.NewGuid(),
            Amount = 320m,
            MerchantName = "Uber",
            Category = "Travel",
            PaymentMethod = PaymentMethod.Upi,
            TransactionDateUtc = DateTime.UtcNow.AddMinutes(-5),
            RawMessage = "Rs. 320 debited from A/c XX1234 to Uber",
            Fingerprint = "fp-uber-2",
            ReviewStatus = SmsDraftReviewStatus.Pending,
            CreatedAtUtc = DateTime.UtcNow.AddMinutes(-5)
        };
        await _smsDraftRepo.InsertAsync(draft1);
        await _smsDraftRepo.InsertAsync(draft2);

        var pending = JsonSerializer.Deserialize(
            await _client.GetStringAsync($"{_baseUrl}/api/sms/pending"),
            LocalWebJsonContext.Default.SmsPendingResponseDto)!;
        Assert.Equal(2, pending.PendingCount);
        Assert.Equal(0, pending.DismissedCount);

        // Approve draft1 with edited merchant & note
        var approveEdit = new ApproveSmsRequestDto(2047m, "Swiggy Instamart", "Groceries", "CreditCard", DateTime.Now, "Late night groceries");
        var approveResp = await _client.PostAsync(
            $"{_baseUrl}/api/sms/{draft1.Id}/approve",
            new StringContent(JsonSerializer.Serialize(approveEdit, LocalWebJsonContext.Default.ApproveSmsRequestDto), Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, approveResp.StatusCode);
        var createdExpense = JsonSerializer.Deserialize(await approveResp.Content.ReadAsStringAsync(), LocalWebJsonContext.Default.ExpenseDto)!;
        Assert.Equal("Swiggy Instamart", createdExpense.MerchantName);
        Assert.Equal("Groceries", createdExpense.Category);
        Assert.Equal("CreditCard", createdExpense.PaymentMethod);
        Assert.Equal("Late night groceries", createdExpense.Note);

        // Dismiss draft2
        var dismissResp = await _client.PostAsync($"{_baseUrl}/api/sms/{draft2.Id}/dismiss", new StringContent("", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, dismissResp.StatusCode);

        var afterDismiss = JsonSerializer.Deserialize(
            await _client.GetStringAsync($"{_baseUrl}/api/sms/pending"),
            LocalWebJsonContext.Default.SmsPendingResponseDto)!;
        Assert.Equal(0, afterDismiss.PendingCount);
        Assert.Equal(1, afterDismiss.DismissedCount);

        // Restore dismissed
        var restoreResp = await _client.PostAsync($"{_baseUrl}/api/sms/restore-dismissed", new StringContent("", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, restoreResp.StatusCode);
        var restored = JsonSerializer.Deserialize(await restoreResp.Content.ReadAsStringAsync(), LocalWebJsonContext.Default.RestoreSmsResponseDto)!;
        Assert.Equal(1, restored.RestoredCount);
        Assert.Equal(1, restored.PendingCount);

        // Scan endpoint
        var scanResp = await _client.PostAsync($"{_baseUrl}/api/sms/scan?days=7", new StringContent("", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, scanResp.StatusCode);
        var scan = JsonSerializer.Deserialize(await scanResp.Content.ReadAsStringAsync(), LocalWebJsonContext.Default.SmsScanResponseDto)!;
        Assert.True(scan.PermissionGranted);
    }

    [Fact]
    public async Task CsvAnalyze_Import_Export_AndSettingsStats_WorkEndToEnd()
    {
        await LoginAsync();

        var csv = "Transaction Statement for 9876543210,,,,,,,\n" +
                  "Duration,\"01 Apr, 2026 - 30 Apr, 2026\",,,,,,,\n" +
                  ",,,,,,,\n" +
                  "Date,Time,Transaction Details,Transaction ID,UTR,Transaction Type,Credit/debit instrument,Amount\n" +
                  "\"Apr 05, 2026\",02:30 PM,Paid to Chai Point,T2001,UTR123456,DEBIT,Paid by XXXX1234,120.00\n" +
                  "\"Apr 06, 2026\",09:15 AM,Paid to Metro Rail,T2002,UTR654321,DEBIT,Paid by XXXX1234,65.00\n";

        var analyzeResp = await _client.PostAsync(
            $"{_baseUrl}/api/csv/analyze?fileName=april.csv",
            new StringContent(csv, Encoding.UTF8, "text/csv"));
        Assert.Equal(HttpStatusCode.OK, analyzeResp.StatusCode);
        var analyzed = JsonSerializer.Deserialize(await analyzeResp.Content.ReadAsStringAsync(), LocalWebJsonContext.Default.CsvAnalyzeResponseDto)!;
        Assert.Equal(2, analyzed.TotalExpensesCount);
        Assert.Equal(185m, analyzed.TotalAmount);

        var importPayload = JsonSerializer.Serialize(new CsvImportRequestDto(analyzed.Expenses), LocalWebJsonContext.Default.CsvImportRequestDto);
        var importResp = await _client.PostAsync($"{_baseUrl}/api/csv/import", new StringContent(importPayload, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, importResp.StatusCode);
        var imported = JsonSerializer.Deserialize(await importResp.Content.ReadAsStringAsync(), LocalWebJsonContext.Default.CsvImportResponseDto)!;
        Assert.Equal(2, imported.Inserted);

        var exportResp = await _client.GetAsync($"{_baseUrl}/api/export/csv?year=2026&month=4");
        Assert.Equal(HttpStatusCode.OK, exportResp.StatusCode);
        Assert.True(exportResp.Content.Headers.ContentDisposition?.DispositionType == "attachment");
        var exportedCsv = await exportResp.Content.ReadAsStringAsync();
        Assert.Contains("Chai Point", exportedCsv);
        Assert.Contains("Metro Rail", exportedCsv);

        var stats = JsonSerializer.Deserialize(
            await _client.GetStringAsync($"{_baseUrl}/api/settings/stats"),
            LocalWebJsonContext.Default.AppStatsDto)!;
        Assert.Equal(2, stats.TotalExpensesCount);
        Assert.Equal(185m, stats.TotalLifetimeSpend);
        Assert.Contains("Cash", stats.PaymentMethods);
        Assert.Contains("Recorded", stats.Statuses);
    }

    [Fact]
    public async Task Logout_InvalidatesSession_AndRestartRotatesPin()
    {
        await LoginAsync();
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync($"{_baseUrl}/api/expenses")).StatusCode);

        var logoutResp = await _client.PostAsync($"{_baseUrl}/api/auth/logout", new StringContent("", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, logoutResp.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync($"{_baseUrl}/api/expenses")).StatusCode);

        // Login again, stop and restart server -> old token rejected
        using var tokenClient = new HttpClient(new HttpClientHandler { UseCookies = false });
        var firstLogin = await LoginAsync(tokenClient);

        await _server.StopAsync();
        Assert.False(_server.IsRunning);

        var restarted = await _server.StartAsync(port: 0);
        Assert.True(restarted.IsRunning);
        _baseUrl = restarted.Url!;
        _pin = restarted.PinCode!;

        using var oldTokenReq = new HttpRequestMessage(HttpMethod.Get, $"{_baseUrl}/api/expenses");
        oldTokenReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", firstLogin.Token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await tokenClient.SendAsync(oldTokenReq)).StatusCode);
    }

    [Fact]
    public void IsAllowedClientIp_AllowsLoopbackAndPrivateLan_RejectsPublicIps()
    {
        Assert.True(LocalWebSessionAuth.IsAllowedClientIp(IPAddress.Loopback));
        Assert.True(LocalWebSessionAuth.IsAllowedClientIp(IPAddress.IPv6Loopback));
        Assert.True(LocalWebSessionAuth.IsAllowedClientIp(IPAddress.Parse("10.0.0.5")));
        Assert.True(LocalWebSessionAuth.IsAllowedClientIp(IPAddress.Parse("172.16.4.2")));
        Assert.True(LocalWebSessionAuth.IsAllowedClientIp(IPAddress.Parse("192.168.1.42")));
        Assert.True(LocalWebSessionAuth.IsAllowedClientIp(IPAddress.Parse("::ffff:192.168.1.42")));

        Assert.False(LocalWebSessionAuth.IsAllowedClientIp(IPAddress.Parse("8.8.8.8")));
        Assert.False(LocalWebSessionAuth.IsAllowedClientIp(IPAddress.Parse("172.32.0.1")));
        Assert.False(LocalWebSessionAuth.IsAllowedClientIp(IPAddress.Parse("1.1.1.1")));
        Assert.False(LocalWebSessionAuth.IsAllowedClientIp(null));
    }

    private sealed class FakeSmsReaderService : ISmsReaderService
    {
        private readonly ISmsDraftRepository _draftRepo;
        private readonly IExpenseRepository _expenseRepo;

        public event EventHandler? DraftsChanged;
        public bool IsSupported => true;
        public bool IsAutoCaptureEnabled { get; set; }
        public bool IsAutoScanOnOpenEnabled { get; set; } = true;
        public bool IsBackgroundSetupRecommended => false;

        public FakeSmsReaderService(ISmsDraftRepository draftRepo, IExpenseRepository expenseRepo)
        {
            _draftRepo = draftRepo;
            _expenseRepo = expenseRepo;
        }

        public Task<bool> HasPermissionAsync() => Task.FromResult(true);
        public Task<bool> RequestPermissionAsync() => Task.FromResult(true);
        public Task<SmsScanSummary> ScanInboxAsync(int daysBack = 30) =>
            Task.FromResult(new SmsScanSummary { PermissionGranted = true, TotalMessagesScanned = 5, NewDraftsAdded = 0 });
        public Task SyncAutoCaptureAsync() => Task.CompletedTask;
        public Task<List<SmsTransactionDraft>> GetPendingDraftsAsync() => _draftRepo.GetPendingAsync();
        public Task<int> GetPendingCountAsync() => _draftRepo.GetPendingCountAsync();
        public Task<int> GetDismissedCountAsync() => _draftRepo.GetDismissedCountAsync();
        public Task<int> RestoreDismissedDraftsAsync() => _draftRepo.RestoreDismissedAsync();

        public async Task<Expense> ApproveDraftAsync(SmsTransactionDraft draft)
        {
            var expense = new Expense
            {
                Id = Guid.NewGuid(),
                Amount = draft.Amount,
                Currency = "INR",
                MerchantName = draft.MerchantName,
                Category = draft.Category,
                PaymentMethod = draft.PaymentMethod,
                Note = draft.Note,
                EntryType = ExpenseEntryType.Manual,
                Status = ExpenseStatus.Recorded,
                ExpenseDateUtc = draft.TransactionDateUtc,
                CreatedAtUtc = DateTime.UtcNow,
                CompletedAtUtc = DateTime.UtcNow
            };
            await _expenseRepo.InsertAsync(expense);
            draft.ReviewStatus = SmsDraftReviewStatus.Approved;
            await _draftRepo.UpdateAsync(draft);
            DraftsChanged?.Invoke(this, EventArgs.Empty);
            return expense;
        }

        public async Task DismissDraftAsync(SmsTransactionDraft draft)
        {
            draft.ReviewStatus = SmsDraftReviewStatus.Dismissed;
            await _draftRepo.UpdateAsync(draft);
            DraftsChanged?.Invoke(this, EventArgs.Empty);
        }

        public Task OpenAutostartSettingsAsync() => Task.CompletedTask;
        public Task OpenNotificationBadgeSettingsAsync() => Task.CompletedTask;
        public void MarkLiveBroadcastCaptured() { }
        public void NotifyDraftsUpdated() => DraftsChanged?.Invoke(this, EventArgs.Empty);
    }
}
