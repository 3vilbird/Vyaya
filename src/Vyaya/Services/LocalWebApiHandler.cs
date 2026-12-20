using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Vyaya.Models;

namespace Vyaya.Services;

public sealed class LocalWebApiHandler
{
    private readonly IExpenseService _expenseService;
    private readonly ICategoryService _categoryService;
    private readonly IExpenseReportService _reportService;
    private readonly ICsvImportService _csvImportService;
    private readonly IExportService _exportService;
    private readonly ISmsReaderService _smsReaderService;
    private readonly LocalWebSessionAuth _auth;
    private readonly Action _onDataChanged;
    private readonly Func<string, Task<string?>> _assetLoader;

    public LocalWebApiHandler(
        IExpenseService expenseService,
        ICategoryService categoryService,
        IExpenseReportService reportService,
        ICsvImportService csvImportService,
        IExportService exportService,
        ISmsReaderService smsReaderService,
        LocalWebSessionAuth auth,
        Action onDataChanged,
        Func<string, Task<string?>> assetLoader)
    {
        _expenseService = expenseService;
        _categoryService = categoryService;
        _reportService = reportService;
        _csvImportService = csvImportService;
        _exportService = exportService;
        _smsReaderService = smsReaderService;
        _auth = auth;
        _onDataChanged = onDataChanged;
        _assetLoader = assetLoader;
    }

    public async Task<LocalWebHttpResponse> HandleAsync(LocalWebHttpRequest req)
    {
        try
        {
            if (req.Method == "GET" && (req.Path == "/" || req.Path == "/index.html"))
                return await ServeAssetAsync("index.html", "text/html; charset=utf-8");

            if (req.Method == "GET" && req.Path == "/styles.css")
                return await ServeAssetAsync("styles.css", "text/css; charset=utf-8");

            if (req.Method == "GET" && req.Path == "/app.js")
                return await ServeAssetAsync("app.js", "application/javascript; charset=utf-8");

            if (req.Method == "GET" && req.Path == "/api/health")
                return JsonOk(new HealthResponseDto("ok", "Vyaya"), LocalWebJsonContext.Default.HealthResponseDto);

            if (req.Method == "GET" && req.Path == "/api/auth/status")
                return JsonOk(new AuthStatusResponseDto(_auth.IsAuthenticated(req)), LocalWebJsonContext.Default.AuthStatusResponseDto);

            if (req.Method == "POST" && req.Path == "/api/auth/login")
                return HandleLogin(req);

            if (req.Method == "POST" && req.Path == "/api/auth/logout")
                return HandleLogout(req);

            if (!req.Path.StartsWith("/api/", StringComparison.Ordinal))
                return JsonError(404, "Not Found", "Not found.");

            if (!_auth.IsAuthenticated(req))
                return JsonError(401, "Unauthorized", "Please enter the session PIN shown in Vyaya Settings.");

            // Summaries & reports
            if (req.Method == "GET" && req.Path == "/api/summary")
                return await HandleMonthlySummaryAsync(req);

            if (req.Method == "GET" && req.Path == "/api/summary/annual")
                return await HandleAnnualSummaryAsync(req);

            // Expenses CRUD
            if (req.Method == "GET" && req.Path == "/api/expenses")
                return await HandleListExpensesAsync(req);

            if (req.Method == "POST" && req.Path == "/api/expenses")
                return await HandleCreateExpenseAsync(req);

            if (req.Path.StartsWith("/api/expenses/", StringComparison.Ordinal))
                return await HandleExpenseItemAsync(req);

            // Categories
            if (req.Method == "GET" && req.Path == "/api/categories")
                return await HandleListCategoriesAsync(req);

            if (req.Method == "POST" && req.Path == "/api/categories")
                return await HandleCreateCategoryAsync(req);

            // Bank SMS review queue
            if (req.Method == "GET" && req.Path == "/api/sms/pending")
                return await HandleSmsPendingAsync();

            if (req.Method == "POST" && req.Path == "/api/sms/scan")
                return await HandleSmsScanAsync(req);

            if (req.Method == "POST" && req.Path == "/api/sms/restore-dismissed")
                return await HandleSmsRestoreDismissedAsync();

            if (req.Method == "POST" && req.Path.StartsWith("/api/sms/", StringComparison.Ordinal))
                return await HandleSmsItemActionAsync(req);

            // CSV import & export
            if (req.Method == "POST" && req.Path == "/api/csv/analyze")
                return await HandleCsvAnalyzeAsync(req);

            if (req.Method == "POST" && req.Path == "/api/csv/import")
                return await HandleCsvImportAsync(req);

            if (req.Method == "GET" && req.Path == "/api/export/csv")
                return await HandleExportCsvAsync(req);

            // Stats & metadata
            if (req.Method == "GET" && req.Path == "/api/settings/stats")
                return await HandleStatsAsync();

            return JsonError(404, "Not Found", $"Endpoint not found: {req.Method} {req.Path}");
        }
        catch (JsonException)
        {
            return JsonError(400, "Bad Request", "Invalid JSON payload.");
        }
        catch (Exception ex)
        {
            return JsonError(500, "Internal Server Error", ex.Message);
        }
    }

    private async Task<LocalWebHttpResponse> ServeAssetAsync(string fileName, string contentType)
    {
        var content = await _assetLoader(fileName);
        if (content != null)
            return LocalWebHttpResponse.Text(200, "OK", content, contentType);

        if (fileName == "index.html")
        {
            const string fallback = """
                <!doctype html>
                <html lang="en"><head><meta charset="utf-8"/><title>Vyaya Web</title></head>
                <body style="font-family:system-ui,sans-serif;background:#0B0C10;color:#fff;padding:2rem">
                <h1>Vyaya (व्यय)</h1><p>Local web server is running.</p></body></html>
                """;
            return LocalWebHttpResponse.Text(200, "OK", fallback, contentType);
        }

        return JsonError(404, "Not Found", $"Asset not found: {fileName}");
    }

    private LocalWebHttpResponse HandleLogin(LocalWebHttpRequest req)
    {
        if (_auth.IsLockedOut(req.ClientIp, out int retrySeconds))
        {
            var resp = JsonError(429, "Too Many Requests", $"Too many invalid PIN attempts. Try again in {retrySeconds}s.");
            resp.ExtraHeaders["Retry-After"] = retrySeconds.ToString(CultureInfo.InvariantCulture);
            return resp;
        }

        var dto = Deserialize(req, LocalWebJsonContext.Default.LoginRequestDto);
        if (dto == null || string.IsNullOrWhiteSpace(dto.Pin))
            return JsonError(400, "Bad Request", "PIN is required.");

        if (!_auth.TryLogin(req.ClientIp, dto.Pin, out var token))
            return JsonError(401, "Unauthorized", "Invalid PIN. Check the Session PIN shown on your phone.");

        var response = JsonOk(new LoginResponseDto(true, token, "Signed in."), LocalWebJsonContext.Default.LoginResponseDto);
        response.ExtraHeaders["Set-Cookie"] = $"{LocalWebSessionAuth.SessionCookieName}={token}; Path=/; HttpOnly; SameSite=Strict";
        return response;
    }

    private LocalWebHttpResponse HandleLogout(LocalWebHttpRequest req)
    {
        _auth.Logout(req);
        var response = JsonOk(new OkResponseDto(true, "Signed out."), LocalWebJsonContext.Default.OkResponseDto);
        response.ExtraHeaders["Set-Cookie"] = $"{LocalWebSessionAuth.SessionCookieName}=; Path=/; HttpOnly; SameSite=Strict; Max-Age=0";
        return response;
    }

    private async Task<LocalWebHttpResponse> HandleMonthlySummaryAsync(LocalWebHttpRequest req)
    {
        var now = DateTime.Now;
        int year = TryGetInt(req.Query, "year", now.Year, 2000, 2100);
        int month = TryGetInt(req.Query, "month", now.Month, 1, 12);

        var summary = await _reportService.GetMonthlySummaryAsync(year, month);
        return JsonOk(MapSummary(summary), LocalWebJsonContext.Default.MonthlySummaryDto);
    }

    private async Task<LocalWebHttpResponse> HandleAnnualSummaryAsync(LocalWebHttpRequest req)
    {
        int year = TryGetInt(req.Query, "year", DateTime.Now.Year, 2000, 2100);
        var summaries = await _reportService.GetAnnualSummaryAsync(year);
        return JsonOk(summaries.Select(MapSummary).ToList(), LocalWebJsonContext.Default.ListMonthlySummaryDto);
    }

    private async Task<LocalWebHttpResponse> HandleListExpensesAsync(LocalWebHttpRequest req)
    {
        req.Query.TryGetValue("q", out var q);
        req.Query.TryGetValue("category", out var category);
        req.Query.TryGetValue("method", out var methodStr);
        req.Query.TryGetValue("status", out var statusStr);

        if (string.Equals(category, "All", StringComparison.OrdinalIgnoreCase))
            category = null;

        PaymentMethod? method = ParseEnumNullable<PaymentMethod>(methodStr);
        ExpenseStatus? status = ParseEnumNullable<ExpenseStatus>(statusStr);

        var list = await _expenseService.SearchExpensesAsync(q, category, method, status);

        if (req.Query.TryGetValue("year", out var yearStr) && int.TryParse(yearStr, out int year) &&
            req.Query.TryGetValue("month", out var monthStr) && int.TryParse(monthStr, out int month) &&
            month >= 1 && month <= 12)
        {
            list = list.Where(e => e.EffectiveDateLocal.Year == year && e.EffectiveDateLocal.Month == month).ToList();
        }

        if (req.Query.TryGetValue("limit", out var limitStr) && int.TryParse(limitStr, out int limit) && limit > 0)
        {
            list = list.Take(limit).ToList();
        }

        return JsonOk(list.Select(MapExpense).ToList(), LocalWebJsonContext.Default.ListExpenseDto);
    }

    private async Task<LocalWebHttpResponse> HandleCreateExpenseAsync(LocalWebHttpRequest req)
    {
        var dto = Deserialize(req, LocalWebJsonContext.Default.CreateExpenseRequestDto);
        if (dto == null || dto.Amount <= 0)
            return JsonError(400, "Bad Request", "Amount must be greater than zero.");

        var category = string.IsNullOrWhiteSpace(dto.Category) ? "Other" : dto.Category.Trim();
        var method = ParsePaymentMethodOrDefault(dto.PaymentMethod, PaymentMethod.Cash);
        var expenseDate = NormalizeInputDate(dto.ExpenseDate);

        var created = await _expenseService.CreateManualExpenseAsync(dto.Amount, category, method, dto.Note, expenseDate);

        bool needsExtraUpdate = false;
        if (!string.IsNullOrWhiteSpace(dto.MerchantName))
        {
            created.MerchantName = dto.MerchantName.Trim();
            needsExtraUpdate = true;
        }
        if (!string.IsNullOrWhiteSpace(dto.UpiId))
        {
            created.UpiId = dto.UpiId.Trim();
            needsExtraUpdate = true;
        }
        if (!string.IsNullOrWhiteSpace(dto.PaymentReference))
        {
            created.PaymentReference = dto.PaymentReference.Trim();
            needsExtraUpdate = true;
        }
        if (!string.IsNullOrWhiteSpace(dto.Status) && Enum.TryParse<ExpenseStatus>(dto.Status, true, out var parsedStatus))
        {
            created.Status = parsedStatus;
            needsExtraUpdate = true;
        }

        if (needsExtraUpdate)
        {
            await _expenseService.UpdateExpenseDetailsAsync(created);
        }

        _onDataChanged();
        return Json(201, "Created", MapExpense(created), LocalWebJsonContext.Default.ExpenseDto);
    }

    private async Task<LocalWebHttpResponse> HandleExpenseItemAsync(LocalWebHttpRequest req)
    {
        var remainder = req.Path["/api/expenses/".Length..];
        var segments = remainder.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || !Guid.TryParse(segments[0], out var id))
            return JsonError(400, "Bad Request", "Invalid expense ID.");

        if (segments.Length == 2 && segments[1] == "status" && req.Method == "PATCH")
        {
            var statusDto = Deserialize(req, LocalWebJsonContext.Default.UpdateExpenseStatusRequestDto);
            if (statusDto == null || !Enum.TryParse<ExpenseStatus>(statusDto.Status, true, out var newStatus))
                return JsonError(400, "Bad Request", "Valid expense status is required.");

            bool updated = await _expenseService.UpdateExpenseStatusAsync(id, newStatus, statusDto.PaymentReference);
            if (!updated)
                return JsonError(404, "Not Found", "Expense not found.");

            _onDataChanged();
            var refreshed = await _expenseService.GetExpenseByIdAsync(id);
            return refreshed != null
                ? JsonOk(MapExpense(refreshed), LocalWebJsonContext.Default.ExpenseDto)
                : JsonOk(new OkResponseDto(true, "Status updated."), LocalWebJsonContext.Default.OkResponseDto);
        }

        if (segments.Length != 1)
            return JsonError(404, "Not Found", "Not found.");

        if (req.Method == "GET")
        {
            var expense = await _expenseService.GetExpenseByIdAsync(id);
            return expense != null
                ? JsonOk(MapExpense(expense), LocalWebJsonContext.Default.ExpenseDto)
                : JsonError(404, "Not Found", "Expense not found.");
        }

        if (req.Method == "PUT")
        {
            var existing = await _expenseService.GetExpenseByIdAsync(id);
            if (existing == null)
                return JsonError(404, "Not Found", "Expense not found.");

            var dto = Deserialize(req, LocalWebJsonContext.Default.UpdateExpenseRequestDto);
            if (dto == null || dto.Amount <= 0)
                return JsonError(400, "Bad Request", "Amount must be greater than zero.");

            existing.Amount = dto.Amount;
            existing.MerchantName = string.IsNullOrWhiteSpace(dto.MerchantName) ? null : dto.MerchantName.Trim();
            existing.Category = string.IsNullOrWhiteSpace(dto.Category) ? "Other" : dto.Category.Trim();
            existing.PaymentMethod = ParsePaymentMethodOrDefault(dto.PaymentMethod, existing.PaymentMethod);
            existing.Note = string.IsNullOrWhiteSpace(dto.Note) ? null : dto.Note.Trim();
            existing.UpiId = string.IsNullOrWhiteSpace(dto.UpiId) ? null : dto.UpiId.Trim();
            existing.PaymentReference = string.IsNullOrWhiteSpace(dto.PaymentReference) ? null : dto.PaymentReference.Trim();

            if (dto.ExpenseDate.HasValue)
            {
                existing.ExpenseDateUtc = ToUtc(dto.ExpenseDate.Value);
            }

            if (!string.IsNullOrWhiteSpace(dto.Status) && Enum.TryParse<ExpenseStatus>(dto.Status, true, out var status))
            {
                existing.Status = status;
                if (status == ExpenseStatus.Paid || status == ExpenseStatus.Recorded)
                {
                    existing.CompletedAtUtc ??= DateTime.UtcNow;
                }
            }

            await _expenseService.UpdateExpenseDetailsAsync(existing);
            _onDataChanged();
            return JsonOk(MapExpense(existing), LocalWebJsonContext.Default.ExpenseDto);
        }

        if (req.Method == "DELETE")
        {
            bool deleted = await _expenseService.DeleteExpenseAsync(id);
            if (!deleted)
                return JsonError(404, "Not Found", "Expense not found.");

            _onDataChanged();
            return JsonOk(new OkResponseDto(true, "Expense deleted."), LocalWebJsonContext.Default.OkResponseDto);
        }

        return JsonError(405, "Method Not Allowed", "Method not allowed.");
    }

    private async Task<LocalWebHttpResponse> HandleListCategoriesAsync(LocalWebHttpRequest req)
    {
        req.Query.TryGetValue("q", out var q);
        var categories = string.IsNullOrWhiteSpace(q)
            ? await _categoryService.GetCategoriesAsync()
            : await _categoryService.SearchCategoriesAsync(q);

        var dtos = categories.Select(c => new CategoryDto(c.Id, c.Name, c.Icon, c.ColorHex, c.IsDefault, c.Keywords)).ToList();
        return JsonOk(dtos, LocalWebJsonContext.Default.ListCategoryDto);
    }

    private async Task<LocalWebHttpResponse> HandleCreateCategoryAsync(LocalWebHttpRequest req)
    {
        var dto = Deserialize(req, LocalWebJsonContext.Default.CreateCategoryRequestDto);
        if (dto == null || string.IsNullOrWhiteSpace(dto.Name))
            return JsonError(400, "Bad Request", "Category name is required.");

        var existing = await _categoryService.GetCategoryByNameAsync(dto.Name.Trim());
        if (existing != null)
            return JsonError(409, "Conflict", $"Category '{dto.Name.Trim()}' already exists.");

        var created = await _categoryService.AddCustomCategoryAsync(
            dto.Name,
            string.IsNullOrWhiteSpace(dto.Icon) ? "📁" : dto.Icon.Trim(),
            string.IsNullOrWhiteSpace(dto.ColorHex) ? "#0A84FF" : dto.ColorHex.Trim());

        _onDataChanged();
        return Json(
            201,
            "Created",
            new CategoryDto(created.Id, created.Name, created.Icon, created.ColorHex, created.IsDefault, created.Keywords),
            LocalWebJsonContext.Default.CategoryDto);
    }

    private async Task<LocalWebHttpResponse> HandleSmsPendingAsync()
    {
        var drafts = await _smsReaderService.GetPendingDraftsAsync();
        int dismissed = await _smsReaderService.GetDismissedCountAsync();

        var response = new SmsPendingResponseDto(
            drafts.Count,
            dismissed,
            drafts.Select(MapSmsDraft).ToList());

        return JsonOk(response, LocalWebJsonContext.Default.SmsPendingResponseDto);
    }

    private async Task<LocalWebHttpResponse> HandleSmsScanAsync(LocalWebHttpRequest req)
    {
        int daysBack = TryGetInt(req.Query, "days", 30, 1, 365);
        var summary = await _smsReaderService.ScanInboxAsync(daysBack);
        int pending = await _smsReaderService.GetPendingCountAsync();
        int dismissed = await _smsReaderService.GetDismissedCountAsync();

        if (summary.NewDraftsAdded > 0)
            _onDataChanged();

        return JsonOk(
            new SmsScanResponseDto(summary.PermissionGranted, summary.TotalMessagesScanned, summary.NewDraftsAdded, pending, dismissed),
            LocalWebJsonContext.Default.SmsScanResponseDto);
    }

    private async Task<LocalWebHttpResponse> HandleSmsRestoreDismissedAsync()
    {
        int restored = await _smsReaderService.RestoreDismissedDraftsAsync();
        int pending = await _smsReaderService.GetPendingCountAsync();
        int dismissed = await _smsReaderService.GetDismissedCountAsync();

        if (restored > 0)
            _onDataChanged();

        return JsonOk(
            new RestoreSmsResponseDto(restored, pending, dismissed),
            LocalWebJsonContext.Default.RestoreSmsResponseDto);
    }

    private async Task<LocalWebHttpResponse> HandleSmsItemActionAsync(LocalWebHttpRequest req)
    {
        var remainder = req.Path["/api/sms/".Length..];
        var segments = remainder.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length != 2 || !Guid.TryParse(segments[0], out var id))
            return JsonError(400, "Bad Request", "Invalid SMS draft ID.");

        var pending = await _smsReaderService.GetPendingDraftsAsync();
        var draft = pending.FirstOrDefault(d => d.Id == id);
        if (draft == null)
            return JsonError(404, "Not Found", "Pending SMS draft not found.");

        if (segments[1] == "approve")
        {
            if (req.Body.Length > 0)
            {
                var edit = Deserialize(req, LocalWebJsonContext.Default.ApproveSmsRequestDto);
                if (edit != null)
                {
                    if (edit.Amount.HasValue)
                    {
                        if (edit.Amount.Value <= 0)
                            return JsonError(400, "Bad Request", "Amount must be greater than zero.");
                        draft.Amount = edit.Amount.Value;
                    }
                    if (edit.MerchantName != null)
                        draft.MerchantName = edit.MerchantName.Trim();
                    if (!string.IsNullOrWhiteSpace(edit.Category))
                        draft.Category = edit.Category.Trim();
                    if (!string.IsNullOrWhiteSpace(edit.PaymentMethod))
                        draft.PaymentMethod = ParsePaymentMethodOrDefault(edit.PaymentMethod, draft.PaymentMethod);
                    if (edit.TransactionDate.HasValue)
                        draft.TransactionDateUtc = ToUtc(edit.TransactionDate.Value);
                    if (edit.Note != null)
                        draft.Note = edit.Note.Trim();
                }
            }

            var expense = await _smsReaderService.ApproveDraftAsync(draft);
            _onDataChanged();
            return JsonOk(MapExpense(expense), LocalWebJsonContext.Default.ExpenseDto);
        }

        if (segments[1] == "dismiss")
        {
            await _smsReaderService.DismissDraftAsync(draft);
            _onDataChanged();
            return JsonOk(new OkResponseDto(true, "SMS draft dismissed."), LocalWebJsonContext.Default.OkResponseDto);
        }

        return JsonError(404, "Not Found", "Unknown SMS action.");
    }

    private async Task<LocalWebHttpResponse> HandleCsvAnalyzeAsync(LocalWebHttpRequest req)
    {
        if (req.Body.Length == 0)
            return JsonError(400, "Bad Request", "CSV file content is empty.");

        var fileName = req.Query.TryGetValue("fileName", out var fn) && !string.IsNullOrWhiteSpace(fn)
            ? fn.Trim()
            : "statement.csv";

        byte[] csvBytes = ExtractCsvPayload(req);
        using var stream = new MemoryStream(csvBytes);
        CsvStatementAnalysisResult result;
        try
        {
            result = await _csvImportService.ProcessCsvStreamAsync(stream, fileName);
        }
        catch (Exception ex) when (ex is FormatException or InvalidOperationException)
        {
            return JsonError(400, "Bad Request", ex.Message);
        }

        var dto = new CsvAnalyzeResponseDto(
            result.FileName,
            result.StatementTitle,
            result.AccountOrPhone,
            result.Duration,
            result.TotalRecords,
            result.TotalExpensesCount,
            result.TotalAmount,
            result.AverageAmount,
            result.FormattedTotalAmount,
            result.FormattedAverageAmount,
            result.CategorySummaries.Select(MapCategorySummary).ToList(),
            result.Expenses.Select(e => new CreateExpenseRequestDto(
                e.Amount,
                e.MerchantName,
                e.Category ?? "Other",
                e.PaymentMethod.ToString(),
                e.Note,
                e.EffectiveDateLocal,
                e.Status.ToString(),
                e.UpiId,
                e.PaymentReference)).ToList());

        return JsonOk(dto, LocalWebJsonContext.Default.CsvAnalyzeResponseDto);
    }

    private async Task<LocalWebHttpResponse> HandleCsvImportAsync(LocalWebHttpRequest req)
    {
        var dto = Deserialize(req, LocalWebJsonContext.Default.CsvImportRequestDto);
        if (dto?.Expenses == null || dto.Expenses.Count == 0)
            return JsonError(400, "Bad Request", "No expenses supplied to import.");

        var expenses = dto.Expenses
            .Where(e => e.Amount > 0)
            .Select(e =>
            {
                var utc = ToUtc(NormalizeInputDate(e.ExpenseDate));
                return new Expense
                {
                    Id = Guid.NewGuid(),
                    Amount = e.Amount,
                    Currency = "INR",
                    MerchantName = string.IsNullOrWhiteSpace(e.MerchantName) ? null : e.MerchantName.Trim(),
                    Category = string.IsNullOrWhiteSpace(e.Category) ? "Other" : e.Category.Trim(),
                    PaymentMethod = ParsePaymentMethodOrDefault(e.PaymentMethod, PaymentMethod.Upi),
                    Note = string.IsNullOrWhiteSpace(e.Note) ? null : e.Note.Trim(),
                    UpiId = string.IsNullOrWhiteSpace(e.UpiId) ? null : e.UpiId.Trim(),
                    PaymentReference = string.IsNullOrWhiteSpace(e.PaymentReference) ? null : e.PaymentReference.Trim(),
                    EntryType = ExpenseEntryType.Manual,
                    Status = Enum.TryParse<ExpenseStatus>(e.Status, true, out var st) ? st : ExpenseStatus.Paid,
                    CreatedAtUtc = DateTime.UtcNow,
                    ExpenseDateUtc = utc,
                    CompletedAtUtc = utc
                };
            })
            .ToList();

        var (inserted, skipped) = await _csvImportService.ImportToDatabaseAsync(expenses);
        if (inserted > 0)
            _onDataChanged();

        return JsonOk(new CsvImportResponseDto(inserted, skipped), LocalWebJsonContext.Default.CsvImportResponseDto);
    }

    private async Task<LocalWebHttpResponse> HandleExportCsvAsync(LocalWebHttpRequest req)
    {
        List<Expense> expenses;
        string filePrefix = "Vyaya_All_Expenses";

        if (req.Query.TryGetValue("year", out var yearStr) && int.TryParse(yearStr, out int year) &&
            req.Query.TryGetValue("month", out var monthStr) && int.TryParse(monthStr, out int month) &&
            month >= 1 && month <= 12)
        {
            expenses = await _expenseService.GetExpensesByMonthAsync(year, month);
            filePrefix = $"Vyaya_Expenses_{year:D4}_{month:D2}";
        }
        else
        {
            expenses = await _expenseService.GetAllExpensesAsync();
        }

        var csv = await _exportService.GenerateExportCsvAsync(expenses);
        var response = LocalWebHttpResponse.Bytes(200, "OK", Encoding.UTF8.GetBytes(csv), "text/csv; charset=utf-8");
        response.ExtraHeaders["Content-Disposition"] = $"attachment; filename=\"{filePrefix}.csv\"";
        return response;
    }

    private async Task<LocalWebHttpResponse> HandleStatsAsync()
    {
        var all = await _expenseService.GetAllExpensesAsync();
        decimal spend = all
            .Where(e => e.Status == ExpenseStatus.Paid || e.Status == ExpenseStatus.Recorded)
            .Sum(e => e.Amount);

        var culture = new CultureInfo("en-IN");
        string formatted = spend % 1 == 0
            ? $"₹{spend.ToString("N0", culture)}"
            : $"₹{spend.ToString("N2", culture)}";

        int pendingSms = await _smsReaderService.GetPendingCountAsync();
        int dismissedSms = await _smsReaderService.GetDismissedCountAsync();

        string displayVersion = "1.0.0";
        string appVersion = "-";
        try
        {
            displayVersion = AppInfo.Current.VersionString;
            appVersion = AppInfo.Current.BuildString;
        }
        catch
        {
            displayVersion = typeof(LocalWebApiHandler).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
        }

        var dto = new AppStatsDto(
            all.Count,
            spend,
            formatted,
            pendingSms,
            dismissedSms,
            displayVersion,
            appVersion,
            Enum.GetNames<PaymentMethod>().ToList(),
            Enum.GetNames<ExpenseStatus>().ToList());

        return JsonOk(dto, LocalWebJsonContext.Default.AppStatsDto);
    }

    private static byte[] ExtractCsvPayload(LocalWebHttpRequest req)
    {
        if (req.Headers.TryGetValue("Content-Type", out var ct) &&
            ct.Contains("multipart/form-data", StringComparison.OrdinalIgnoreCase))
        {
            var rawText = req.GetBodyAsUtf8();
            int idx = ct.IndexOf("boundary=", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                var boundary = "--" + ct[(idx + "boundary=".Length)..].Trim().Trim('"');
                var parts = rawText.Split(boundary, StringSplitOptions.RemoveEmptyEntries);
                foreach (var part in parts)
                {
                    if (!part.Contains("filename=", StringComparison.OrdinalIgnoreCase))
                        continue;

                    int headerEnd = part.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                    if (headerEnd < 0)
                        headerEnd = part.IndexOf("\n\n", StringComparison.Ordinal);
                    if (headerEnd < 0)
                        continue;

                    int sepLen = part[headerEnd] == '\r' ? 4 : 2;
                    var content = part[(headerEnd + sepLen)..].TrimEnd('\r', '\n', '-');
                    return Encoding.UTF8.GetBytes(content);
                }
            }
        }

        return req.Body;
    }

    private static ExpenseDto MapExpense(Expense e) =>
        new(
            e.Id,
            e.Amount,
            e.Currency,
            e.MerchantName,
            e.DisplayTitle,
            e.Category ?? "Other",
            e.PaymentMethod.ToString(),
            e.EntryType.ToString(),
            e.Status.ToString(),
            e.StatusText,
            e.StatusColor,
            e.EffectiveDateLocal,
            e.FormattedDate,
            e.FormattedDateTime,
            e.FormattedAmount,
            e.Note,
            e.UpiId,
            e.UpiTransactionNote,
            e.PaymentReference);

    private static MonthlySummaryDto MapSummary(MonthlyExpenseSummary s) =>
        new(
            s.Year,
            s.Month,
            s.MonthName,
            s.TotalAmount,
            s.TransactionCount,
            s.AverageAmount,
            s.FormattedTotalAmount,
            s.FormattedAverageAmount,
            s.CategoryTotals.Select(MapCategorySummary).ToList(),
            s.PaymentMethodTotals.Select(m => new PaymentMethodSummaryDto(
                m.PaymentMethod.ToString(),
                m.Name,
                m.TotalAmount,
                m.Percentage,
                m.Count,
                m.Icon,
                m.ColorHex,
                m.FormattedAmount,
                m.FormattedPercentage)).ToList());

    private static CategorySummaryDto MapCategorySummary(CategoryExpenseSummary c) =>
        new(
            c.CategoryName,
            c.TotalAmount,
            c.Percentage,
            c.Count,
            c.Icon,
            c.ColorHex,
            c.FormattedAmount,
            c.FormattedPercentage);

    private static SmsDraftDto MapSmsDraft(SmsTransactionDraft d) =>
        new(
            d.Id,
            d.Sender,
            d.RawMessage,
            d.EffectiveDateLocal,
            d.FormattedDateTime,
            d.Amount,
            d.FormattedAmount,
            d.MerchantName,
            d.DisplayTitle,
            d.Category,
            d.PaymentMethod.ToString(),
            d.Reference,
            d.Note);

    private static T? Deserialize<T>(LocalWebHttpRequest req, JsonTypeInfo<T> typeInfo)
    {
        if (req.Body.Length == 0)
            return default;

        return JsonSerializer.Deserialize(req.Body, typeInfo);
    }

    private static LocalWebHttpResponse JsonOk<T>(T value, JsonTypeInfo<T> typeInfo) =>
        Json(200, "OK", value, typeInfo);

    private static LocalWebHttpResponse Json<T>(int code, string reason, T value, JsonTypeInfo<T> typeInfo) =>
        LocalWebHttpResponse.Json(code, reason, JsonSerializer.Serialize(value, typeInfo));

    private static LocalWebHttpResponse JsonError(int code, string reason, string message) =>
        Json(code, reason, new ErrorResponseDto(message), LocalWebJsonContext.Default.ErrorResponseDto);

    private static int TryGetInt(Dictionary<string, string> query, string key, int fallback, int min, int max)
    {
        if (query.TryGetValue(key, out var raw) && int.TryParse(raw, out int val) && val >= min && val <= max)
            return val;
        return fallback;
    }

    private static T? ParseEnumNullable<T>(string? raw) where T : struct, Enum
    {
        if (string.IsNullOrWhiteSpace(raw) || string.Equals(raw, "All", StringComparison.OrdinalIgnoreCase))
            return null;

        return Enum.TryParse<T>(raw.Trim(), true, out var parsed) ? parsed : null;
    }

    private static PaymentMethod ParsePaymentMethodOrDefault(string? raw, PaymentMethod fallback) =>
        Enum.TryParse<PaymentMethod>(raw?.Trim(), true, out var parsed) ? parsed : fallback;

    private static DateTime NormalizeInputDate(DateTime? raw) =>
        raw ?? DateTime.Now;

    private static DateTime ToUtc(DateTime value)
    {
        if (value.Kind == DateTimeKind.Utc)
            return value;
        if (value.Kind == DateTimeKind.Local)
            return value.ToUniversalTime();
        return DateTime.SpecifyKind(value, DateTimeKind.Local).ToUniversalTime();
    }
}
