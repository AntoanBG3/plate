using Plate.Core.Text;

namespace Plate.Core.Nutrition;

/// <summary>One matched food to name.</summary>
/// <param name="Typed">What the user wrote for it, as context only.</param>
/// <param name="DatabaseName">The food's name in the account's language.</param>
/// <param name="DatabaseNameEn">The food's English name when <paramref name="DatabaseName"/> is another language.</param>
/// <param name="State">Raw or cooked as the database names say; the name must not contradict it.</param>
public record NameRequest(string Typed, string DatabaseName, string? DatabaseNameEn, FoodState State);

/// <summary>A namer's answer for one food, unchecked.</summary>
/// <param name="Name">The short name, without the status.</param>
/// <param name="Status">How the food is, as its database name says ("raw", "boiled", "dried", "canned"); null when it says nothing.</param>
public record FoodName(string? Name, string? Status);

/// <summary>Writes a short everyday name and a status for each matched food, from its database name (SPEC 6.1).</summary>
public interface IFoodNamer
{
    /// <summary>One answer per request, in order (null where none came back); null when naming failed or is unavailable.</summary>
    Task<IReadOnlyList<FoodName?>?> NameAsync(IReadOnlyList<NameRequest> items, CancellationToken ct);
}

public static class FoodNaming
{
    public const int MaxLength = 60;
    public const int MaxStatusLength = 30;

    private static readonly string[] ExtraStatusWords =
        ["dried", "canned", "frozen", "smoked", "pickled", "processed", "dehydrated",
         "сушен", "консерв", "замразен", "пушен", "маринов", "преработен"];

    /// <summary>
    /// Whether a database food name is long or structured enough to benefit from the LLM namer (SPEC 6.1).
    /// Short, plain names without commas, parentheses, slashes or preparation/status words ("Honey", "Кетчуп",
    /// "Пресни картофи") need no shortening and skip the model call.
    /// </summary>
    public static bool NeedsShortening(string? databaseName)
    {
        if (string.IsNullOrWhiteSpace(databaseName))
        {
            return false;
        }

        var name = Tidy(databaseName);
        if (name.Length > 40 || name.Contains(',') || name.Contains('(') || name.Contains(')') || name.Contains('/'))
        {
            return true;
        }

        if (name.Split(' ').Length > 4 || FoodStates.FromName(name) != FoodState.NotApplicable)
        {
            return true;
        }

        var lower = name.ToLowerInvariant();
        return ExtraStatusWords.Any(lower.Contains);
    }

    /// <summary>
    /// The proposed name, tidied, or null when it can't stand in for the database name: empty, longer than
    /// <see cref="MaxLength"/>, starting with an amount, or raw where the food is cooked (or the other way round).
    /// A name that leaves the state out is fine; the status beside it shows the state.
    /// </summary>
    public static string? Accept(string? proposed, FoodState databaseState)
    {
        if (string.IsNullOrWhiteSpace(proposed))
        {
            return null;
        }

        var name = Tidy(proposed);
        return name.Length > MaxLength || FoodText.HasLeadingAmount(name) || Contradicts(name, databaseState) ? null : name;
    }

    /// <summary>
    /// The proposed status, tidied, or null when it can't be shown beside the name: empty, longer than
    /// <see cref="MaxStatusLength"/> or three words, with a number in it, or raw where the food is cooked (or the other way round).
    /// </summary>
    public static string? AcceptStatus(string? proposed, FoodState databaseState)
    {
        if (string.IsNullOrWhiteSpace(proposed))
        {
            return null;
        }

        var status = Tidy(proposed).ToLowerInvariant();
        return status.Length > MaxStatusLength || status.Split(' ').Length > 3 || status.Any(char.IsDigit) || Contradicts(status, databaseState)
            ? null
            : status;
    }

    /// <summary>
    /// Whether <paramref name="name"/> already says <paramref name="status"/>, so showing it beside the name would only
    /// repeat it: "pickled" beside "Sour cucumber pickles", "печени" beside "Печени чушки", or a plain "cooked" beside a
    /// name with any cooking word in it ("Grilled chicken").
    /// </summary>
    public static bool Repeats(string? name, string status)
    {
        var said = Words(name).Select(Stem).ToHashSet();
        var stems = Words(status).Select(Stem).ToList();
        return stems.Count > 0 && (stems.All(said.Contains)
            || stems is ["cook" or "готвен" or "сготвен"] && FoodStates.FromName(name) == FoodState.Cooked);
    }

    private static readonly string[] StemEndings = ["ing", "ed", "es", "ите", "ата", "ото", "ият", "ия", "e", "s", "а", "о", "и"];

    private static IEnumerable<string> Words(string? text) =>
        (text ?? "").ToLowerInvariant().Split([' ', ',', '(', ')', '-', '/', '.', ';', ':'], StringSplitOptions.RemoveEmptyEntries);

    // "pickled" and "pickles" to "pickl", "печени" and "печена" to "печен". At least three letters stay, so "fried" and
    // "fries" meet while "raw" is left alone.
    private static string Stem(string word) =>
        StemEndings.FirstOrDefault(e => word.Length >= e.Length + 3 && word.EndsWith(e, StringComparison.Ordinal)) is { } ending
            ? word[..^ending.Length] : word;

    private static string Tidy(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static bool Contradicts(string text, FoodState databaseState)
    {
        var state = FoodStates.FromName(text);
        // Any raw/cooked disagreement, or a state added where the database name has none.
        return state != FoodState.NotApplicable && state != databaseState;
    }
}
