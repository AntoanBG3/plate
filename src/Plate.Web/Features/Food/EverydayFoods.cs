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
internal static class EverydayFoods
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
        if (!File.Exists(path))
        {
            return [];
        }

        return File.ReadLines(path).Skip(1).Where(line => line.Trim().Length > 0).Select(UsdaSeed.ParseCsvLine)
            .Select(f => new EverydayFood(List(f[1]), List(f[2]), Name(f[3]), Name(f[4]), Name(f[5])))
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
        string.IsNullOrWhiteSpace(name) ? null : ByWord.Value.GetValueOrDefault(string.Join(' ', Words(name).Select(FoodMatcher.Stem)));

    /// <summary>
    /// The row for an item that is just an everyday word, decided once from both names. What the user wrote has to be
    /// the word itself, or its Cyrillic reading when typed in Latin letters. The parser's English has to mean the same
    /// food: a word of the same row, or only words the row's own names have ("bread, white" for "хляб"). "soy milk" for
    /// "мляко" and "chicken breast" for "пилешко" know more than the word, so there is no default. A preparation turns it
    /// off too, unless it is only how the food was cut.
    /// </summary>
    public static EverydayFood? For(ParsedFoodItem item)
    {
        var (typed, english, reading) = Names(item);
        if (ProductVariants.IsUnspecifiedOil(item, reading) || !string.IsNullOrWhiteSpace(item.Preparation) && !FoodMatcher.IsOnlyCutting(item.Preparation)
            || (Find(typed) ?? Find(reading)) is not { } row)
        {
            return null;
        }

        return Find(english) is { } other ? (other.Food == row.Food ? row : null)
            : string.IsNullOrWhiteSpace(english) || Describes(row, State(item), english) ? row : null;
    }

    /// <summary>The parser's state, or what its English name says when it gave none ("potatoes, boiled" for "картофи").</summary>
    public static FoodState State(ParsedFoodItem item) =>
        item.State == FoodState.NotApplicable ? FoodStates.FromName(item.NameEn) : item.State;

    /// <summary>The rows either name is a word of, also where <see cref="For"/> finds them at odds: their foods belong among the decider's options.</summary>
    public static IEnumerable<EverydayFood> Mentioned(ParsedFoodItem item)
    {
        var (typed, english, reading) = Names(item);
        return new[] { Find(typed) ?? Find(reading), Find(english) }.OfType<EverydayFood>().Distinct();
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
        var known = row.English.Concat(row.For(state).Select(f => f.Name)).SelectMany(FoodMatcher.Words).Select(FoodMatcher.Stem).ToHashSet();
        return FoodMatcher.Words(english).All(w => StateWords.Contains(w) || known.Contains(FoodMatcher.Stem(w)));
    }

    /// <summary>Every key a listed word answers to: one per form its words may meet ("хлебче" also for "хлебчета").</summary>
    internal static IEnumerable<string> Keys(string name) =>
        Words(name).Aggregate((IEnumerable<string>)[""], (keys, word) => keys.SelectMany(k => FoodMatcher.Forms(word).Select(f => k.Length == 0 ? f : k + " " + f)));

    /// <summary>A name's words in spoken order, so the parser's "milk, whole" is "whole milk".</summary>
    private static IEnumerable<string> Words(string name) =>
        FoodMatcher.Words(name.Split(',', StringSplitOptions.TrimEntries) is [var food, var kind] ? kind + " " + food : name)
            .Select(w => w.Trim('.', ';', ':', '!', '?', '"', '„', '“')).Where(w => w.Length > 0);
}
