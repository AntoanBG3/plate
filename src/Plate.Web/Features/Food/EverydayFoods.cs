using System.Globalization;
using System.Text.RegularExpressions;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Core.Text;
using Plate.Web.Data.Seed;

namespace Plate.Web.Features.Food;

/// <summary>A shared food by the name that is the same in every install: USDA's English name or the reference table's Bulgarian one.</summary>
internal readonly record struct SharedFoodName(FoodSource Source, string Name);

/// <summary>One row of everyday-foods.csv: words people use for one plain food, and the food they mean.</summary>
/// <param name="Food">Null for a vague word ("salad", "супа"), which no single food stands for.</param>
/// <param name="Cooked">The food when the parser read the item as cooked; without one, a raw <paramref name="Food"/> doesn't apply then.</param>
/// <param name="Fallback">Stands in where this install lacks <paramref name="Food"/>.</param>
internal sealed record EverydayFood(IReadOnlyList<string> English, IReadOnlyList<string> Bulgarian, SharedFoodName? Food, SharedFoodName? Cooked, SharedFoodName? Fallback)
{
    public bool Vague => Food is null;

    /// <summary>English the parser gives the Bulgarian word that means another food when typed itself: "veal" for "телешко".</summary>
    public IReadOnlyList<string> Translations { get; init; } = [];

    public IEnumerable<SharedFoodName> Foods => new[] { Food, Cooked, Fallback }.OfType<SharedFoodName>();

    /// <summary>The foods that fit an item in this state, best first: none when the row only has the other state's.</summary>
    public IEnumerable<SharedFoodName> For(FoodState state)
    {
        SharedFoodName?[] names = state == FoodState.Cooked && Cooked is not null ? [Cooked] : [Food, Fallback];
        return names.OfType<SharedFoodName>()
            .Where(n => FoodStates.FromName(n.Name) is var named && (named == FoodState.NotApplicable || state == FoodState.NotApplicable || named == state));
    }

    /// <summary>The food for an item in this state, among those this install has; null when none is, and the row is ignored.</summary>
    public FoodMatch? Pick(FoodState state, IReadOnlyDictionary<SharedFoodName, FoodMatch> stored) =>
        For(state).Select(stored.GetValueOrDefault).FirstOrDefault(f => f is not null);
}

/// <summary>
/// What a bare everyday word means (SPEC 6.1): "хляб" is white bread, not whichever of eighty breads has the shortest
/// name. The words and their foods are data (Data/Seed/everyday-foods.csv). Unspecified cooking oil is not in it: that
/// rule reads whole phrases ("oil for frying", "растително масло за готвене"), so it stays in <see cref="ProductVariants"/>.
/// </summary>
internal static partial class EverydayFoods
{
    public static readonly string DefaultPath = Path.Combine(AppContext.BaseDirectory, "Data", "Seed", "everyday-foods.csv");

    private static readonly Lazy<IReadOnlyList<EverydayFood>> Table = new(() => Load(DefaultPath));

    private static readonly Lazy<Dictionary<string, EverydayFood>> ByWord = new(() =>
    {
        var byWord = new Dictionary<string, EverydayFood>();
        foreach (var row in Rows)
        {
            foreach (var key in row.English.Concat(row.Bulgarian).SelectMany(Keys))
            {
                byWord.TryAdd(key, row);
            }
        }

        return byWord;
    });

    public static IReadOnlyList<EverydayFood> Rows => Table.Value;

    /// <summary>The state words the parser may add to its English name from its own reading ("cooked rice" for "ориз").</summary>
    private static readonly HashSet<string> StateWords = ["raw", "uncooked", "dry", "cooked"];

    internal static IReadOnlyList<EverydayFood> Load(string path)
    {
        return File.ReadLines(path).Skip(1).Where(line => line.Trim().Length > 0).Select(UsdaSeed.ParseCsvLine)
            .Select(f => new EverydayFood(List(f[1]).Where(w => w[0] != '~').ToList(), List(f[2]), Name(f[3]), Name(f[4]), Name(f[5]))
            {
                Translations = List(f[1]).Where(w => w[0] == '~').Select(w => w[1..]).ToList(),
            })
            .ToList();

        static string[] List(string words) => words.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        static SharedFoodName? Name(string field) =>
            field.Length == 0 ? null
            : field.StartsWith("usda:", StringComparison.Ordinal) ? new(FoodSource.Usda, field["usda:".Length..])
            : field.StartsWith("reference:", StringComparison.Ordinal) ? new(FoodSource.Reference, field["reference:".Length..])
            : throw new FormatException($"everyday-foods.csv: \"{field}\" has no usda: or reference: before the food's name.");
    }

    /// <summary>The row whose word this whole name is, in any number or ending; null when it says anything more.</summary>
    public static EverydayFood? Find(string? name) =>
        string.IsNullOrWhiteSpace(name) ? null : ByWord.Value.GetValueOrDefault(Key(name));

    /// <summary>
    /// The name without words that say how it was made and not what it is ("home-made", "натурален"); the name itself when
    /// nothing else is in it. Natural chocolate is the dark one, so there the word stays.
    /// </summary>
    internal static string Plain(string name)
    {
        var rest = HomeMade().Replace(name, " ");
        if (!Chocolate().IsMatch(name)) rest = Natural().Replace(rest, " ");
        return rest == name || !rest.Any(char.IsLetter) ? name
            : string.Join(' ', rest.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim(' ', ',');
    }

    [GeneratedRegex(@"(?<!\p{L})(?:home[- ]?made|домаш(?:ен|ния|ният|на|ната|но|ното|ни|ните))(?!\p{L})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HomeMade();

    [GeneratedRegex(@"(?<!\p{L})(?:natural|натурал(?:ен|ния|ният|на|ната|но|ното|ни|ните))(?!\p{L})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Natural();

    [GeneratedRegex("шоколад|chocolate", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Chocolate();

    private static string Key(string name) => string.Join(' ', Words(name).Select(FoodMatcher.Stem));

    /// <summary>One of the row's words is in this name, among others: "Шопска салата" for the row of "салата".</summary>
    public static bool IsKindOf(EverydayFood row, string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        var words = Words(name).SelectMany(FoodMatcher.Forms).ToHashSet();
        return row.English.Concat(row.Bulgarian).Any(w => Words(w).All(part => FoodMatcher.Forms(part).Any(words.Contains)));
    }

    /// <summary>
    /// The row for an item that is just an everyday word, decided once from both names. What the user wrote has to be
    /// the word itself, or its Cyrillic reading when typed in Latin letters. The parser's English has to mean the same
    /// food: a word of the same row, or only words the row's own names have ("bread, white" for "хляб"). "soy milk" for
    /// "мляко" and "chicken breast" for "пилешко" know more than the word, so there is no default. A preparation turns it
    /// off too, unless it is only how the food was cut or already in the name: the parser gives "варено" for "варено телешко".
    /// </summary>
    public static EverydayFood? For(ParsedFoodItem item)
    {
        var (typed, english, reading) = Names(item);
        if (ProductVariants.IsUnspecifiedOil(item, reading) || SaysMore(item.Preparation, typed, english, reading)
            || (Find(typed) ?? Find(reading)) is not { } row)
        {
            return null;
        }

        if (typed != english && row.Translations.SelectMany(Keys).Contains(Key(english)))
        {
            return row;
        }

        // "Какао" is the powder, "какао" the parser calls hot cocoa is the drink: that row takes "cocoa" for its own too.
        return Find(english) is { } other ? (other.Food == row.Food ? row : typed != english && Siblings(row).Contains(other) ? other : null)
            : string.IsNullOrWhiteSpace(english) || Describes(row, State(item), english) ? row : null;
    }

    // One way of cooking in the words the parser gives for it, as FoodMatcher.Stem leaves them ("fri" is from "fries").
    private static readonly string[][] Cooked = [["варен", "сварен", "boiled"], ["пържен", "изпържен", "fried", "fri"], ["печен", "изпечен", "запечен", "baked", "roasted"], ["препечен", "toast", "toasted"]];

    // How warm it was served, by the same stems. It is the same food.
    private static readonly HashSet<string> Warmth = ["горещ", "топл", "топъл", "студен", "hot", "warm", "cold", "iced"];

    /// <summary>
    /// The preparation has a word that none of the names has, in any ending or in the other language: "варено" and "boiled"
    /// say nothing new about "варени яйца", nor "горещо" about "какао", but "печени" and "в еър фрайър" do about "пържени
    /// картофи".
    /// </summary>
    private static bool SaysMore(string? preparation, string typed, string english, string? reading)
    {
        if (string.IsNullOrWhiteSpace(preparation) || FoodMatcher.IsOnlyCutting(preparation)) return false;
        var said = FoodMatcher.Words($"{typed} {english} {reading}").Select(FoodMatcher.Stem).ToHashSet();
        return FoodMatcher.Words(preparation).Select(FoodMatcher.Stem).Any(w => !said.Contains(w) && !Warmth.Contains(w) && !Cooked.Any(way => way.Contains(w) && way.Any(said.Contains)));
    }

    /// <summary>The rows that take a word of this one for their own English ("~"): hot cocoa for cocoa, boiled beef and the soup for beef.</summary>
    public static IEnumerable<EverydayFood> Siblings(EverydayFood row) => Rows.Where(other => other != row && other.Translations.Intersect(row.English).Any());

    /// <summary>The parser's state, or what its English name says when it gave none ("potatoes, boiled" for "картофи").</summary>
    public static FoodState State(ParsedFoodItem item) =>
        item.State == FoodState.NotApplicable ? FoodStates.FromName(item.NameEn) : item.State;

    /// <summary>The rows either name is a word of, also where <see cref="For"/> finds them at odds, and their siblings: their foods belong among the decider's options.</summary>
    public static IEnumerable<EverydayFood> Mentioned(ParsedFoodItem item)
    {
        var (typed, english, reading) = Names(item);
        var rows = new[] { Find(typed) ?? Find(reading), Find(english) }.OfType<EverydayFood>().ToList();
        return rows.Concat(rows.SelectMany(Siblings)).Distinct();
    }

    /// <summary>An oil phrase that only says "oil" leaves the other name to decide: "vegetable oil" for "масло" is butter.</summary>
    private static (string Typed, string English, string? Reading) Names(ParsedFoodItem item)
    {
        var reading = BulgarianLatin.ToCyrillic(item.NameOriginal);
        return ProductVariants.SpecificOilName(item, reading) is { } specific
            ? (specific, specific, reading)
            : (string.IsNullOrWhiteSpace(item.NameOriginal) ? item.NameEn : item.NameOriginal, item.NameEn, reading);
    }

    private static bool Describes(EverydayFood row, FoodState state, string english)
    {
        var foods = row.For(state).Select(f => f.Name).ToList();
        // The parser is told to name a fat level for dairy and "skinless" for poultry, also when the text gives neither.
        if (FatLevel().Match(english) is { Success: true } level)
        {
            if (!foods.Any(f => FatLevel().Match(f) is { Success: true } own && Math.Abs(Percent(own) - Percent(level)) <= 0.5m)) return false;
            english = FatLevel().Replace(english, " ");
        }

        var known = row.English.Concat(foods).SelectMany(FoodMatcher.Words).Select(FoodMatcher.Stem).Except(["fat", "skin"]).ToHashSet();
        if (foods.Any(f => f.Contains("meat only", StringComparison.Ordinal))) known.UnionWith(FoodMatcher.Words("skinless boneless"));
        return FoodMatcher.Words(english).All(w => StateWords.Contains(w) || known.Contains(FoodMatcher.Stem(w)));

        static decimal Percent(Match m) => decimal.Parse(m.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
    }

    [GeneratedRegex(@"(\d+(?:[.,]\d+)?)\s*%(?:\s*(?:milk\s?)?fat)?", RegexOptions.IgnoreCase)]
    private static partial Regex FatLevel();

    /// <summary>Every key a listed word answers to: one per form its words may meet ("хлебче" also for "хлебчета").</summary>
    internal static IEnumerable<string> Keys(string name) =>
        Words(name).Aggregate((IEnumerable<string>)[""], (keys, word) => keys.SelectMany(k => FoodMatcher.Forms(word).Select(f => k.Length == 0 ? f : k + " " + f)));

    /// <summary>
    /// A name's words in spoken order, so the parser's "milk, whole" is "whole milk". "Home-made" comes first and in one
    /// form, so the row of "домашно чили" is also that of "домашното чили" and "chili, home-made".
    /// </summary>
    private static IEnumerable<string> Words(string name)
    {
        name = OneSpace(name);
        var plain = HomeMade().Replace(name, " ").Trim(' ', ',');
        var spoken = plain.Split(',', StringSplitOptions.TrimEntries) is [var food, var kind] ? kind + " " + food : plain;
        return FoodMatcher.Words(HomeMade().IsMatch(name) ? "домашен " + spoken : spoken)
            .Select(w => w.Trim(Punctuation)).Where(w => w.Length > 0);
    }

    private static readonly char[] Punctuation = ['.', ';', ':', '!', '?', '"', '\'', '„', '“', '”', '«', '»', '…', '+', '*', '×', '•'];

    /// <summary>Tabs and non-breaking spaces from pasted text, as plain spaces.</summary>
    private static string OneSpace(string text) => string.Concat(text.Select(c => char.IsWhiteSpace(c) ? ' ' : c));
}
