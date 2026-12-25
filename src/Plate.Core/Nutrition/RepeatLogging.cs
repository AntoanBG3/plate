using System.Text.RegularExpressions;
using Plate.Core.Domain;

namespace Plate.Core.Nutrition;

/// <summary>One past entry of a food: how much, and when it was logged (SPEC 5.10).</summary>
public record AmountUse(decimal Grams, DateTimeOffset CreatedAt);

/// <summary>The amount this account logged last time for a food (SPEC 5.10).</summary>
public static class LastAmount
{
    /// <summary>How far back a past amount still counts.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromDays(90);

    /// <summary>
    /// The grams of the most recent entry in the window, or null. Quick entries (0 g) don't count. The most recent wins
    /// over the most frequent, since an amount changes when a pack size or a habit does.
    /// </summary>
    public static decimal? Pick(IEnumerable<AmountUse> uses, DateTimeOffset now) =>
        uses.Where(u => u.Grams > 0 && u.CreatedAt >= now - Window)
            .OrderByDescending(u => u.CreatedAt)
            .Select(u => (decimal?)u.Grams)
            .FirstOrDefault();
}

/// <summary>One food log entry as the Recent tab sees it.</summary>
public record RecentUse(int EntryId, int? FoodItemId, string Description, Meal Meal, DateOnly Date, DateTimeOffset CreatedAt, decimal Grams);

/// <summary>One Recent row: the entry it is drawn from (the latest of its group) and how often it was logged.</summary>
public record RecentGroup(int LastEntryId, int Times);

/// <summary>The Recent tab's foods for a meal (SPEC 5.10): what the account eats at that meal first.</summary>
public static class RecentOrder
{
    public const int Days = 30;
    public const int Count = 20;

    /// <summary>One row for each food of the last 30 days: first those eaten most often at this meal, then the most often and the latest.</summary>
    public static IReadOnlyList<RecentGroup> For(IEnumerable<RecentUse> uses, Meal meal, DateOnly today)
    {
        var since = today.AddDays(-Days);
        return uses
            .Where(u => u.Date >= since && u.Grams > 0)
            // One row per food, whatever each entry called it ("Banana fruit" from a parse, "Bananas, raw" from Search:
            // QA 2026-11-24 L4); entries without a food (estimates) by name.
            .GroupBy(u => (u.FoodItemId, Key: u.FoodItemId is null ? u.Description.ToLowerInvariant() : ""))
            .Select(g =>
            {
                var last = g.OrderByDescending(u => u.Date).ThenByDescending(u => u.CreatedAt).First();
                return (Last: last, AtMeal: g.Count(u => u.Meal == meal), Times: g.Count());
            })
            .OrderByDescending(x => x.AtMeal)
            .ThenByDescending(x => x.Times)
            .ThenByDescending(x => x.Last.Date)
            .ThenByDescending(x => x.Last.CreatedAt)
            .ThenBy(x => x.Last.Description, StringComparer.Ordinal)
            .Take(Count)
            .Select(x => new RecentGroup(x.Last.EntryId, x.Times))
            .ToList();
    }
}

/// <summary>The key a usual food is stored under: what the user typed for a food, without its amount (SPEC 5.10).</summary>
public static partial class UsualFoods
{
    public const int MaxLength = 100;

    private static readonly HashSet<string> Units = ["g", "гр", "г", "kg", "кг", "ml", "мл", "l", "л", "бр"];

    /// <summary>The key for a typed food, or null when nothing is left without the amount.</summary>
    public static string? Key(string? typed)
    {
        if (string.IsNullOrWhiteSpace(typed))
        {
            return null;
        }

        var tokens = typed.ToLowerInvariant()
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(TrimEdges)
            .Where(t => t.Length > 0)
            .ToList();

        // "200 g извара", "2 бр. банани": an amount, then maybe its unit.
        while (tokens.Count > 0 && IsAmount(tokens[0]))
        {
            var number = IsNumber(tokens[0]);
            tokens.RemoveAt(0);
            if (number && tokens.Count > 0 && Units.Contains(tokens[0]))
            {
                tokens.RemoveAt(0);
            }
        }

        // "извара 200 g", "извара 200г".
        while (tokens.Count > 0)
        {
            if (IsAmount(tokens[^1]))
            {
                tokens.RemoveAt(tokens.Count - 1);
            }
            else if (tokens.Count > 1 && Units.Contains(tokens[^1]) && IsNumber(tokens[^2]))
            {
                tokens.RemoveRange(tokens.Count - 2, 2);
            }
            else
            {
                break;
            }
        }

        var key = string.Join(' ', tokens);
        return key.Length == 0 ? null : key.Length > MaxLength ? key[..MaxLength] : key;
    }

    /// <summary>Punctuation at a word's edges goes; inside a word ("7-up", "1/2") and a percent sign ("2%") stay.</summary>
    internal static string TrimEdges(string token)
    {
        int start = 0, end = token.Length;
        while (start < end && IsEdge(token[start]))
        {
            start++;
        }

        while (end > start && IsEdge(token[end - 1]))
        {
            end--;
        }

        return token[start..end];
    }

    private static bool IsEdge(char c) => c != '%' && (char.IsPunctuation(c) || char.IsSymbol(c));

    private static bool IsNumber(string token) => Number().IsMatch(token);

    /// <summary>Whether a word is an amount: "200", "1/2", "200г".</summary>
    internal static bool IsAmount(string token) => IsNumber(token) || NumberWithUnit().IsMatch(token);

    [GeneratedRegex(@"^(\d+([.,]\d+)?|\d+/\d+|[½¼¾⅓⅔])$")]
    private static partial Regex Number();

    [GeneratedRegex(@"^(\d+([.,]\d+)?|\d+/\d+)(g|гр|г|kg|кг|ml|мл|l|л|бр)$")]
    private static partial Regex NumberWithUnit();
}

/// <summary>
/// Foods from the account's own log that match a single food being typed on the Type tab (SPEC 5.10), so it can be
/// logged again without a model call.
/// </summary>
public static partial class TypedSuggestions
{
    public const int Days = 90;
    public const int Count = 5;
    public const int MinLength = 2;

    /// <summary>
    /// The 5.10 key of the text when it names one food, else null: more than one line, a list ("ориз, пиле", "eggs; toast",
    /// "toast + jam"), an amount that isn't a weight or volume ("3 яйца", "2 бр. банани", "свинско филе 193": a count, or a
    /// number whose unit isn't said, which a suggested row would silently replace), or under two characters once its amount
    /// is left out.
    /// </summary>
    public static string? Key(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Trim().IndexOfAny(['\n', '\r', ',', ';', '+']) >= 0)
        {
            return null;
        }

        // A key shorter than the text had an amount left out; one that isn't a weight or volume can't be kept.
        var key = UsualFoods.Key(text);
        if (key != string.Join(' ', Tokens(text)) && Amount(text) is null)
        {
            return null;
        }

        return key is { Length: >= MinLength } ? key : null;
    }

    private static List<string> Tokens(string text) =>
        text.ToLowerInvariant()
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(UsualFoods.TrimEdges)
            .Where(t => t.Length > 0)
            .ToList();

    /// <summary>Every typed word starts a word of the candidate, in any order: "свинско ф" matches "свинско филе".</summary>
    public static bool Matches(string typedKey, string candidateKey)
    {
        var words = candidateKey.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return typedKey.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .All(t => words.Any(w => w.StartsWith(t, StringComparison.Ordinal)));
    }

    /// <summary>
    /// A weight or volume typed before or after the food ("200 г кисело мляко", "свинско филе 193g", "ориз 0,3 кг"), in g
    /// or ml; null for none, a count ("2 бр", "3 яйца"), a bare number, or an amount outside 0 to 3000.
    /// </summary>
    public static decimal? Amount(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var tokens = Tokens(text);
        if (tokens.Count < 2)
        {
            return null;
        }

        var amount = Read(tokens[0], tokens[1]) ?? Read(tokens[0], null)
            ?? (tokens.Count > 2 ? Read(tokens[^2], tokens[^1]) : null) ?? Read(tokens[^1], null);
        return amount is > 0 and <= ReviewQuantity.MaxGrams ? amount : null;
    }

    /// <summary>A number joined to its unit ("200g"), or a number followed by one ("200", "g").</summary>
    private static decimal? Read(string token, string? unit)
    {
        var m = unit is null ? Joined().Match(token) : Number().Match(token);
        if (!m.Success)
        {
            return null;
        }

        var u = unit ?? m.Groups["unit"].Value;
        var factor = u switch
        {
            "g" or "гр" or "г" or "ml" or "мл" => 1m,
            "kg" or "кг" or "l" or "л" => 1000m,
            _ => 0m,
        };
        var value = decimal.Parse(m.Groups["n"].Value.Replace(',', '.'), System.Globalization.CultureInfo.InvariantCulture);
        return factor == 0 ? null : value * factor;
    }

    /// <summary>
    /// Up to five foods (one per food, estimates by name, as on Recent) logged in the last 90 days whose name, or any
    /// words the account typed for the food (its usual-food phrases), match the typed key. A name equal to the key comes
    /// first, then the Recent order: times at the meal, times in all, the latest entry, the name.
    /// </summary>
    public static IReadOnlyList<RecentGroup> For(IEnumerable<RecentUse> uses, IReadOnlyDictionary<int, IReadOnlyCollection<string>> phrases,
        string typedKey, Meal meal, DateOnly today)
    {
        var since = today.AddDays(-Days);
        return uses
            .Where(u => u.Date >= since && u.Grams > 0)
            .GroupBy(u => (u.FoodItemId, Key: u.FoodItemId is null ? u.Description.ToLowerInvariant() : ""))
            .Select(g =>
            {
                var keys = g.Select(u => UsualFoods.Key(u.Description)).OfType<string>()
                    .Concat(g.Key.FoodItemId is { } id && phrases.TryGetValue(id, out var p) ? p : [])
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
                var last = g.OrderByDescending(u => u.Date).ThenByDescending(u => u.CreatedAt).First();
                return (Last: last, Keys: keys, AtMeal: g.Count(u => u.Meal == meal), Times: g.Count());
            })
            .Where(x => x.Keys.Any(k => Matches(typedKey, k)))
            .OrderByDescending(x => x.Keys.Contains(typedKey))
            .ThenByDescending(x => x.AtMeal)
            .ThenByDescending(x => x.Times)
            .ThenByDescending(x => x.Last.Date)
            .ThenByDescending(x => x.Last.CreatedAt)
            .ThenBy(x => x.Last.Description, StringComparer.Ordinal)
            .Take(Count)
            .Select(x => new RecentGroup(x.Last.EntryId, x.Times))
            .ToList();
    }

    [GeneratedRegex(@"^(?<n>\d+([.,]\d+)?)$")]
    private static partial Regex Number();

    [GeneratedRegex(@"^(?<n>\d+([.,]\d+)?)(?<unit>g|гр|г|kg|кг|ml|мл|l|л)$")]
    private static partial Regex Joined();
}
