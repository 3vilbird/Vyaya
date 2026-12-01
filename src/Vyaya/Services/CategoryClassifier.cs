using Vyaya.Models;

namespace Vyaya.Services;

/// <summary>
/// Shared keyword-based category classifier for UPI statements and bank SMS transactions.
/// </summary>
public static class CategoryClassifier
{
    public static readonly (string Category, string[] Keywords)[] SmartRules = new[]
    {
        ("Health", new[] { "pharmacy", "medical", "medi", "drug", "hospital", "clinic", "doctor", "kendra", "aushadhi", "scan", "diagnostic", "apollo", "dental", "diagnostics", "medplus", "pharmeasy", "1mg" }),
        ("Utilities", new[] { "electricity", "cylinder", "bescom", "water bill", "gas maintenance", "cylinder booking", "electricity bill", "water supply", "indane", "hp gas", "bharatgas" }),
        ("Bills", new[] { "recharge", "mobile recharged", "policybazaar", "insurance", "fast_net", "broadband", "wifi", "dth", "postpaid", "airtel", "jio", "bsnl", "vi ", "vodafone", "tataplay", "act fibernet" }),
        ("Travel", new[] { "railways", "indian railways", "ola", "uber", "redbus", "riksha", "depot", "flight", "metro", "auto", "taxi", "toll", "fastag", "irctc", "makaranda riksha", "haveri depot", "rapido", "indigo", "makemytrip" }),
        ("Entertainment", new[] { "district movies", "movies", "cinema", "theatre", "netflix", "hotstar", "pvr", "inox", "bookmyshow", "games", "prime video", "sony liv" }),
        ("Shopping", new[] { "amazon india", "amazon", "jewellers", "leathers", "flipkart", "myntra", "meesho", "shoes", "clothes", "fashion", "garments", "someshwar jewellers", "s.k. leathers", "nykaa", "ajio", "zudio" }),
        ("Vegetables", new[] { "vegetable", "vegetables", "veggies", "sabzi", "fruit", "fruits", "mandi", "marikamba vegetable" }),
        ("Groceries", new[] { "groceries", "grocery", "smart point", "smart sirsi", "provision", "provisions", "supermarket", "milk", "store", "stores", "traders", "totgars", "totagars", "general store", "retail", "masale", "masala", "amazon pay groceries", "pk retail", "sri manjunatha milk", "malleshi general", "mahalasa general", "veeresh stores", "suntee store", "sunti store", "bigbasket", "blinkit", "zepto", "instamart", "dmart", "reliance smart" }),
        ("Restaurants", new[] { "dosa", "upahar", "chats", "platos", "foods", "bakery", "cafe", "restaurant", "dining", "swiggy", "zomato", "kitchen", "divine dosa", "rakesh upahar", "pavan chats", "iyengar bakery", "platos foods", "dominos", "mcdonald", "kfc", "starbucks" }),
        ("Food", new[] { "chaha", "amrut chaha", "tea", "coffee", "chicken", "snacks", "canteen", "lunch", "dinner", "mess", "meal", "byraveshwara chicken", "sweets" }),
        ("Fuel", new[] { "petrol", "diesel", "fuel", "cng", "indian oil", "bharat petroleum", "hpcl", "iocl", "gas station", "shell" }),
        ("Rent", new[] { "rent", "landlord", "flat rent", "house rent", "room rent", "nobroker" }),
        ("Subscriptions", new[] { "icloud", "spotify", "youtube", "apple.com", "google storage", "software", "google play" })
    };

    public static string Classify(string? primaryText, string? secondaryText, Dictionary<string, Category>? categoryMeta = null)
    {
        var text = $"{primaryText} {secondaryText}".ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(text))
            return "Other";

        foreach (var (cat, keywords) in SmartRules)
        {
            foreach (var kw in keywords)
            {
                if (text.Contains(kw, StringComparison.Ordinal))
                    return cat;
            }
        }

        if (categoryMeta != null)
        {
            foreach (var (name, cat) in categoryMeta)
            {
                if (string.IsNullOrWhiteSpace(cat.Keywords))
                    continue;

                var tokens = cat.Keywords.Split(new[] { ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (var token in tokens)
                {
                    if (token.Length >= 3 && text.Contains(token.ToLowerInvariant(), StringComparison.Ordinal))
                        return name;
                }
            }
        }

        return "Other";
    }
}
