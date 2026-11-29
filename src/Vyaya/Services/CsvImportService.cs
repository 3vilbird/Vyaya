using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Vyaya.Data;
using Vyaya.Models;

namespace Vyaya.Services;

public class CsvImportService : ICsvImportService
{
    private readonly IExpenseRepository _expenseRepository;
    private readonly ICategoryRepository _categoryRepository;

    private static readonly Dictionary<string, (string Icon, string ColorHex)> CategoryStyleMap = new(StringComparer.OrdinalIgnoreCase)
    {
        { "Food", ("🍔", "#FF9500") },
        { "Vegetables", ("🥦", "#34C759") },
        { "Groceries", ("🛒", "#30B0C7") },
        { "Restaurants", ("🍽️", "#FF2D55") },
        { "Travel", ("✈️", "#007AFF") },
        { "Fuel", ("⛽", "#FF9500") },
        { "Shopping", ("🛍️", "#AF52DE") },
        { "Bills", ("🧾", "#5856D6") },
        { "Utilities", ("💡", "#FFCC00") },
        { "Entertainment", ("🎬", "#FF3B30") },
        { "Health", ("💊", "#34C759") },
        { "Education", ("📚", "#5856D6") },
        { "Rent", ("🏠", "#A2845E") },
        { "Subscriptions", ("📱", "#007AFF") },
        { "Other", ("📦", "#8E8E93") }
    };

    // Smart Keyword Rules for Auto-Categorization (specifically tuned for UPI & PhonePe statements)
    private static readonly (string Category, string[] Keywords)[] SmartRules = new[]
    {
        ("Health", new[] { "pharmacy", "medical", "medi", "drug", "hospital", "clinic", "doctor", "kendra", "aushadhi", "scan", "diagnostic", "apollo", "dental", "diagnostics" }),
        ("Utilities", new[] { "electricity", "cylinder", "bescom", "water bill", "gas maintenance", "cylinder booking", "electricity bill", "water supply" }),
        ("Bills", new[] { "recharge", "mobile recharged", "policybazaar", "insurance", "fast_net", "broadband", "wifi", "dth", "postpaid", "airtel", "jio", "bsnl", "vi ", "vodafone" }),
        ("Travel", new[] { "railways", "indian railways", "ola", "uber", "redbus", "riksha", "depot", "flight", "metro", "auto", "taxi", "toll", "fastag", "irctc", "makaranda riksha", "haveri depot" }),
        ("Entertainment", new[] { "district movies", "movies", "cinema", "theatre", "netflix", "hotstar", "pvr", "inox", "bookmyshow", "games", "prime video" }),
        ("Shopping", new[] { "amazon india", "jewellers", "leathers", "flipkart", "myntra", "meesho", "shoes", "clothes", "fashion", "garments", "someshwar jewellers", "s.k. leathers" }),
        ("Vegetables", new[] { "vegetable", "vegetables", "veggies", "sabzi", "fruit", "fruits", "mandi", "marikamba vegetable" }),
        ("Groceries", new[] { "groceries", "smart point", "smart sirsi", "provision", "provisions", "supermarket", "milk", "store", "stores", "traders", "totgars", "totagars", "general store", "retail", "masale", "masala", "amazon pay groceries", "pk retail", "sri manjunatha milk", "malleshi general", "mahalasa general", "veeresh stores", "suntee store", "sunti store" }),
        ("Restaurants", new[] { "dosa", "upahar", "chats", "platos", "foods", "bakery", "cafe", "restaurant", "dining", "swiggy", "zomato", "kitchen", "divine dosa", "rakesh upahar", "pavan chats", "iyengar bakery", "platos foods" }),
        ("Food", new[] { "chaha", "amrut chaha", "tea", "coffee", "chicken", "snacks", "canteen", "lunch", "dinner", "mess", "meal", "byraveshwara chicken", "sweets" }),
        ("Fuel", new[] { "petrol", "diesel", "fuel", "cng", "indian oil", "bharat petroleum", "hpcl", "iocl", "gas station" }),
        ("Rent", new[] { "rent", "landlord", "flat rent", "house rent", "room rent" }),
        ("Subscriptions", new[] { "icloud", "spotify", "youtube", "apple.com", "google storage", "software" })
    };

    public CsvImportService(IExpenseRepository expenseRepository, ICategoryRepository categoryRepository)
    {
        _expenseRepository = expenseRepository;
        _categoryRepository = categoryRepository;
    }

    public async Task<CsvStatementAnalysisResult> ProcessCsvFileAsync(string filePath)
    {
        if (!File.Exists(filePath))
            throw new FileNotFoundException($"Statement file not found: {filePath}");

        using var stream = File.OpenRead(filePath);
        return await ProcessCsvStreamAsync(stream, Path.GetFileName(filePath));
    }

    public async Task<CsvStatementAnalysisResult> ProcessCsvStreamAsync(Stream stream, string fileName = "statement.csv")
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, true);
        var lines = new List<string>();

        while (await reader.ReadLineAsync() is { } line)
        {
            lines.Add(line);
        }

        if (lines.Count == 0)
        {
            throw new InvalidOperationException("The uploaded CSV file is empty.");
        }

        // Available categories from database to enrich styling
        var dbCategories = await _categoryRepository.GetAllAsync();
        var categoryMeta = dbCategories.ToDictionary(c => c.Name, c => c, StringComparer.OrdinalIgnoreCase);

        // Detect Format & Parse
        var result = ParseStatement(lines, fileName, categoryMeta);

        // Calculate Totals & Summaries
        CalculateSummaries(result, categoryMeta);

        return result;
    }

    public async Task<(int inserted, int skipped)> ImportToDatabaseAsync(List<Expense> expenses)
    {
        if (expenses == null || expenses.Count == 0)
            return (0, 0);

        var existing = await _expenseRepository.GetAllAsync();
        var existingRefs = new HashSet<string>(
            existing.Where(e => !string.IsNullOrWhiteSpace(e.PaymentReference)).Select(e => e.PaymentReference!),
            StringComparer.OrdinalIgnoreCase
        );

        var toInsert = new List<Expense>();
        int skipped = 0;

        foreach (var exp in expenses)
        {
            // Deduplicate by PaymentReference (Transaction ID)
            if (!string.IsNullOrWhiteSpace(exp.PaymentReference) && existingRefs.Contains(exp.PaymentReference))
            {
                skipped++;
                continue;
            }

            // Secondary check: same effective date, same merchant, and exact same amount
            bool isDuplicate = existing.Any(e => 
                Math.Abs((e.EffectiveDateLocal - exp.EffectiveDateLocal).TotalMinutes) < 2 &&
                string.Equals(e.MerchantName, exp.MerchantName, StringComparison.OrdinalIgnoreCase) &&
                e.Amount == exp.Amount);

            if (isDuplicate)
            {
                skipped++;
                continue;
            }

            toInsert.Add(exp);
            if (!string.IsNullOrWhiteSpace(exp.PaymentReference))
            {
                existingRefs.Add(exp.PaymentReference);
            }
        }

        int inserted = 0;
        if (toInsert.Count > 0)
        {
            inserted = await _expenseRepository.InsertAllAsync(toInsert);
        }

        return (inserted, skipped);
    }

    private CsvStatementAnalysisResult ParseStatement(List<string> lines, string fileName, Dictionary<string, Category> categoryMeta)
    {
        var result = new CsvStatementAnalysisResult
        {
            FileName = fileName,
            StatementTitle = "Expense Statement",
            TotalRecords = 0
        };

        // Scan first 15 lines for PhonePe Statement Metadata
        int headerIndex = -1;
        for (int i = 0; i < Math.Min(lines.Count, 15); i++)
        {
            var line = lines[i];
            if (line.Contains("Transaction Statement for", StringComparison.OrdinalIgnoreCase))
            {
                result.StatementTitle = "PhonePe Statement";
                var parts = ParseCsvLine(line);
                if (parts.Count > 0 && !string.IsNullOrWhiteSpace(parts[0]))
                {
                    result.AccountOrPhone = parts[0].Replace("Transaction Statement for", "").Trim();
                }
            }
            else if (line.Contains("Duration", StringComparison.OrdinalIgnoreCase))
            {
                var parts = ParseCsvLine(line);
                if (parts.Count > 1 && !string.IsNullOrWhiteSpace(parts[1]))
                {
                    result.Duration = parts[1].Trim('\"', ' ');
                }
            }

            // Detect Header
            var tokens = ParseCsvLine(line);
            if (tokens.Any(t => t.Equals("Date", StringComparison.OrdinalIgnoreCase)) &&
               (tokens.Any(t => t.Equals("Amount", StringComparison.OrdinalIgnoreCase)) ||
                tokens.Any(t => t.Equals("Transaction Details", StringComparison.OrdinalIgnoreCase))))
            {
                headerIndex = i;
                break;
            }
        }

        if (headerIndex == -1)
        {
            throw new FormatException("Could not detect a valid CSV header with Date and Amount columns.");
        }

        var headerTokens = ParseCsvLine(lines[headerIndex]);
        var colMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int c = 0; c < headerTokens.Count; c++)
        {
            var clean = headerTokens[c].Trim('\"', ' ');
            if (!string.IsNullOrWhiteSpace(clean) && !colMap.ContainsKey(clean))
            {
                colMap[clean] = c;
            }
        }

        bool isPhonePe = colMap.ContainsKey("Transaction Details") || colMap.ContainsKey("Transaction ID");
        bool isVyayaExport = colMap.ContainsKey("Merchant / Description") && colMap.ContainsKey("Payment Method");

        for (int i = headerIndex + 1; i < lines.Count; i++)
        {
            var line = lines[i].Trim();
            if (string.IsNullOrWhiteSpace(line))
                continue;

            var cols = ParseCsvLine(line);
            if (cols.Count < 2)
                continue;

            result.TotalRecords++;

            try
            {
                Expense? expense = null;
                if (isPhonePe)
                {
                    expense = ParsePhonePeRow(cols, colMap, categoryMeta);
                }
                else if (isVyayaExport)
                {
                    expense = ParseVyayaRow(cols, colMap);
                }
                else
                {
                    expense = ParseGenericRow(cols, colMap, categoryMeta);
                }

                if (expense != null)
                {
                    result.Expenses.Add(expense);
                }
            }
            catch
            {
                // Gracefully ignore corrupt rows
            }
        }

        result.TotalExpensesCount = result.Expenses.Count;
        return result;
    }

    private Expense? ParsePhonePeRow(List<string> cols, Dictionary<string, int> colMap, Dictionary<string, Category> categoryMeta)
    {
        // Check Transaction Type (Only process DEBIT for expenses)
        if (colMap.TryGetValue("Transaction Type", out var typeIdx) && typeIdx < cols.Count)
        {
            var txnType = cols[typeIdx].Trim('\"', ' ');
            if (!string.IsNullOrWhiteSpace(txnType) && !txnType.Equals("DEBIT", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
        }

        // Amount
        if (!colMap.TryGetValue("Amount", out var amtIdx) || amtIdx >= cols.Count)
            return null;

        var amtStr = cols[amtIdx].Trim('\"', ' ').Replace(",", "");
        if (!decimal.TryParse(amtStr, NumberStyles.Any, CultureInfo.InvariantCulture, out var amount) || amount <= 0)
            return null;

        // Date and Time
        DateTime expenseDate = DateTime.UtcNow;
        string dateStr = string.Empty;
        string timeStr = string.Empty;

        if (colMap.TryGetValue("Date", out var dIdx) && dIdx < cols.Count)
            dateStr = cols[dIdx].Trim('\"', ' ');

        if (colMap.TryGetValue("Time", out var tIdx) && tIdx < cols.Count)
            timeStr = cols[tIdx].Trim('\"', ' ');

        expenseDate = ParseDateTime(dateStr, timeStr);

        // Transaction Details
        string details = string.Empty;
        if (colMap.TryGetValue("Transaction Details", out var detIdx) && detIdx < cols.Count)
            details = cols[detIdx].Trim('\"', ' ');

        var (merchantName, cleanNote) = ExtractMerchantAndNote(details);

        // Transaction ID (PaymentReference)
        string txnId = string.Empty;
        if (colMap.TryGetValue("Transaction ID", out var tidIdx) && tidIdx < cols.Count)
            txnId = cols[tidIdx].Trim('\"', ' ');

        // Auto-categorize
        string category = CategorizeExpense(details, merchantName, categoryMeta);

        var expense = new Expense
        {
            Id = Guid.NewGuid(),
            CreatedAtUtc = expenseDate.ToUniversalTime(),
            ExpenseDateUtc = expenseDate.ToUniversalTime(),
            CompletedAtUtc = expenseDate.ToUniversalTime(),
            Amount = amount,
            Currency = "INR",
            MerchantName = merchantName,
            Note = cleanNote,
            UpiTransactionNote = details,
            Category = category,
            EntryType = ExpenseEntryType.UpiScan,
            PaymentMethod = PaymentMethod.Upi,
            Status = ExpenseStatus.Paid,
            PaymentReference = !string.IsNullOrWhiteSpace(txnId) ? txnId : null
        };

        return expense;
    }

    private Expense? ParseVyayaRow(List<string> cols, Dictionary<string, int> colMap)
    {
        if (!colMap.TryGetValue("Amount", out var amtIdx) || amtIdx >= cols.Count)
            return null;

        var amtStr = cols[amtIdx].Trim('\"', ' ').Replace(",", "");
        if (!decimal.TryParse(amtStr, NumberStyles.Any, CultureInfo.InvariantCulture, out var amount) || amount <= 0)
            return null;

        string dateStr = colMap.TryGetValue("Date", out var dIdx) && dIdx < cols.Count ? cols[dIdx].Trim('\"', ' ') : "";
        var expenseDate = ParseDateTime(dateStr, "");

        string desc = colMap.TryGetValue("Merchant / Description", out var descIdx) && descIdx < cols.Count ? cols[descIdx].Trim('\"', ' ') : "Expense";
        string cat = colMap.TryGetValue("Category", out var catIdx) && catIdx < cols.Count ? cols[catIdx].Trim('\"', ' ') : "Other";
        string note = colMap.TryGetValue("Note", out var noteIdx) && noteIdx < cols.Count ? cols[noteIdx].Trim('\"', ' ') : "";
        string upiId = colMap.TryGetValue("UPI ID", out var upiIdx) && upiIdx < cols.Count ? cols[upiIdx].Trim('\"', ' ') : "";
        string reference = colMap.TryGetValue("Payment Reference", out var refIdx) && refIdx < cols.Count ? cols[refIdx].Trim('\"', ' ') : "";

        PaymentMethod method = PaymentMethod.Upi;
        if (colMap.TryGetValue("Payment Method", out var methIdx) && methIdx < cols.Count)
        {
            Enum.TryParse<PaymentMethod>(cols[methIdx].Trim('\"', ' '), true, out method);
        }

        ExpenseStatus status = ExpenseStatus.Paid;
        if (colMap.TryGetValue("Status", out var statIdx) && statIdx < cols.Count)
        {
            Enum.TryParse<ExpenseStatus>(cols[statIdx].Trim('\"', ' '), true, out status);
        }

        return new Expense
        {
            Id = Guid.NewGuid(),
            CreatedAtUtc = expenseDate.ToUniversalTime(),
            ExpenseDateUtc = expenseDate.ToUniversalTime(),
            Amount = amount,
            Currency = "INR",
            MerchantName = desc,
            Category = cat,
            Note = note,
            UpiId = !string.IsNullOrWhiteSpace(upiId) ? upiId : null,
            PaymentReference = !string.IsNullOrWhiteSpace(reference) ? reference : null,
            PaymentMethod = method,
            EntryType = ExpenseEntryType.UpiScan,
            Status = status
        };
    }

    private Expense? ParseGenericRow(List<string> cols, Dictionary<string, int> colMap, Dictionary<string, Category> categoryMeta)
    {
        if (!colMap.TryGetValue("Amount", out var amtIdx) || amtIdx >= cols.Count)
            return null;

        var amtStr = cols[amtIdx].Trim('\"', ' ').Replace(",", "");
        if (!decimal.TryParse(amtStr, NumberStyles.Any, CultureInfo.InvariantCulture, out var amount) || amount <= 0)
            return null;

        string dateStr = colMap.TryGetValue("Date", out var dIdx) && dIdx < cols.Count ? cols[dIdx].Trim('\"', ' ') : "";
        var expenseDate = ParseDateTime(dateStr, "");

        string desc = "Expense";
        foreach (var descKey in new[] { "Description", "Merchant", "Particulars", "Details", "Payee", "Narration" })
        {
            if (colMap.TryGetValue(descKey, out var idx) && idx < cols.Count)
            {
                desc = cols[idx].Trim('\"', ' ');
                break;
            }
        }

        string category = "Other";
        if (colMap.TryGetValue("Category", out var catIdx) && catIdx < cols.Count && !string.IsNullOrWhiteSpace(cols[catIdx]))
        {
            category = cols[catIdx].Trim('\"', ' ');
        }
        else
        {
            category = CategorizeExpense(desc, desc, categoryMeta);
        }

        return new Expense
        {
            Id = Guid.NewGuid(),
            CreatedAtUtc = expenseDate.ToUniversalTime(),
            ExpenseDateUtc = expenseDate.ToUniversalTime(),
            Amount = amount,
            Currency = "INR",
            MerchantName = desc,
            Category = category,
            PaymentMethod = PaymentMethod.Upi,
            EntryType = ExpenseEntryType.UpiScan,
            Status = ExpenseStatus.Paid
        };
    }

    private void CalculateSummaries(CsvStatementAnalysisResult result, Dictionary<string, Category> categoryMeta)
    {
        var totalAmount = result.Expenses.Sum(e => e.Amount);
        var totalCount = result.Expenses.Count;

        result.TotalAmount = totalAmount;
        result.AverageAmount = totalCount > 0 ? Math.Round(totalAmount / totalCount, 2) : 0m;

        // Group by category
        var categoryGroups = result.Expenses
            .GroupBy(e => string.IsNullOrWhiteSpace(e.Category) ? "Other" : e.Category.Trim())
            .Select(g =>
            {
                var catName = g.Key;
                var catTotal = g.Sum(e => e.Amount);
                var percentage = totalAmount > 0 ? (double)(catTotal / totalAmount * 100m) : 0;

                string icon = "📁";
                string colorHex = "#0A84FF";

                if (CategoryStyleMap.TryGetValue(catName, out var style))
                {
                    icon = style.Icon;
                    colorHex = style.ColorHex;
                }
                else if (categoryMeta.TryGetValue(catName, out var dbCat))
                {
                    icon = dbCat.Icon;
                    colorHex = dbCat.ColorHex;
                }

                return new CategoryExpenseSummary
                {
                    CategoryName = catName,
                    TotalAmount = catTotal,
                    Percentage = Math.Round(percentage, 1),
                    Count = g.Count(),
                    Icon = icon,
                    ColorHex = colorHex
                };
            })
            .OrderByDescending(c => c.TotalAmount)
            .ToList();

        result.CategorySummaries = categoryGroups;

        // Build Chart Segments for DonutChartDrawable
        var segments = new List<ChartSegment>();
        foreach (var cat in categoryGroups)
        {
            segments.Add(new ChartSegment
            {
                Name = cat.CategoryName,
                TotalAmount = cat.TotalAmount,
                Percentage = cat.Percentage,
                Count = cat.Count,
                Icon = cat.Icon,
                ColorHex = cat.ColorHex
            });
        }

        result.ChartSegments = segments;
    }

    private (string Merchant, string Note) ExtractMerchantAndNote(string details)
    {
        if (string.IsNullOrWhiteSpace(details))
            return ("Expense", string.Empty);

        var trimmed = details.Trim();

        // PhonePe pattern prefixes
        if (trimmed.StartsWith("Paid to ", StringComparison.OrdinalIgnoreCase))
        {
            var merchant = trimmed.Substring(8).Trim();
            return (merchant, trimmed);
        }

        if (trimmed.StartsWith("Payment to ", StringComparison.OrdinalIgnoreCase))
        {
            var merchant = trimmed.Substring(11).Trim();
            return (merchant, trimmed);
        }

        if (trimmed.StartsWith("Mobile recharged ", StringComparison.OrdinalIgnoreCase))
        {
            return ("Mobile Recharge", trimmed);
        }

        if (trimmed.StartsWith("Electricity bill paid ", StringComparison.OrdinalIgnoreCase))
        {
            return ("Electricity Bill", trimmed);
        }

        if (trimmed.StartsWith("Cylinder Booking payment for ", StringComparison.OrdinalIgnoreCase))
        {
            return ("Cylinder Booking", trimmed);
        }

        return (trimmed, trimmed);
    }

    public string CategorizeExpense(string details, string merchant, Dictionary<string, Category> categoryMeta)
    {
        var text = $"{details} {merchant}".ToLowerInvariant();

        // 1. Check Smart UPI Rules first
        foreach (var (cat, keywords) in SmartRules)
        {
            foreach (var kw in keywords)
            {
                if (text.Contains(kw))
                {
                    return cat;
                }
            }
        }

        // 2. Check Database Category Keywords
        foreach (var (name, cat) in categoryMeta)
        {
            if (string.IsNullOrWhiteSpace(cat.Keywords))
                continue;

            var tokens = cat.Keywords.Split(new[] { ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var token in tokens)
            {
                if (token.Length >= 3 && text.Contains(token.ToLowerInvariant()))
                {
                    return name;
                }
            }
        }

        return "Other";
    }

    private DateTime ParseDateTime(string dateStr, string timeStr)
    {
        if (string.IsNullOrWhiteSpace(dateStr))
            return DateTime.Now;

        string combined = !string.IsNullOrWhiteSpace(timeStr) ? $"{dateStr.Trim()} {timeStr.Trim()}" : dateStr.Trim();

        string[] formats = new[]
        {
            "MMM dd, yyyy h:mm tt",
            "MMM d, yyyy h:mm tt",
            "MMM dd, yyyy hh:mm tt",
            "MMM d, yyyy hh:mm tt",
            "MMM dd, yyyy H:mm",
            "MMM d, yyyy H:mm",
            "dd/MM/yyyy HH:mm",
            "dd/MM/yyyy hh:mm tt",
            "dd-MM-yyyy HH:mm",
            "dd/MM/yyyy",
            "dd-MM-yyyy",
            "yyyy-MM-dd HH:mm:ss",
            "yyyy-MM-dd",
            "MM/dd/yyyy HH:mm",
            "MM/dd/yyyy",
            "d MMM yyyy",
            "dd MMM yyyy"
        };

        if (DateTime.TryParseExact(combined, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            return parsed;
        }

        if (DateTime.TryParse(combined, CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed))
        {
            return parsed;
        }

        return DateTime.Now;
    }

    public static List<string> ParseCsvLine(string line)
    {
        var fields = new List<string>();
        if (string.IsNullOrEmpty(line))
            return fields;

        var current = new StringBuilder();
        bool inQuotes = false;

        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];

            if (c == '"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                {
                    current.Append('"');
                    i++; // Skip escaped quote
                }
                else
                {
                    inQuotes = !inQuotes;
                }
            }
            else if (c == ',' && !inQuotes)
            {
                fields.Add(current.ToString().Trim());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }

        fields.Add(current.ToString().Trim());
        return fields;
    }
}
