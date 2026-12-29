using System.Globalization;
using System.Text.Json;
using Plate.Core.Text;

namespace Plate.Web.Features.Localization;

public static class FoodNames
{
    /// <summary>The Bulgarian name for a Bulgarian interface when the food has one.</summary>
    public static string DisplayName(this Plate.Core.Domain.FoodItem item) =>
        Localizer.IsBulgarian && !string.IsNullOrEmpty(item.NameBg) ? item.NameBg : item.Name;

    public static string DisplayName(this Plate.Core.Nutrition.ProductInfo product) =>
        Localizer.IsBulgarian && !string.IsNullOrEmpty(product.NameBg) ? product.NameBg : product.Name;
}

/// <summary>
/// Looks up user-facing text in the Bulgarian catalogue (Resources/strings.bg.json) when the request's UI culture
/// is Bulgarian. Keys are the English text, so English needs no catalogue and a missing translation shows English.
/// Numbers keep the invariant culture in both languages; only words and dates change.
/// </summary>
public class Localizer
{
    public const string CatalogueFile = "Resources/strings.bg.json";
    public static readonly CultureInfo Bulgarian = CultureInfo.GetCultureInfo("bg-BG");

    private readonly Func<IReadOnlyDictionary<string, string>> bg;

    public Localizer(IReadOnlyDictionary<string, string> catalogue) : this(() => catalogue) { }

    private Localizer(Func<IReadOnlyDictionary<string, string>> catalogue) => bg = catalogue;

    /// <summary>With <paramref name="reload"/> (development) an edited catalogue shows on the next page load, without a restart.</summary>
    public static Localizer Load(string contentRoot, bool reload = false)
    {
        var path = Path.Combine(contentRoot, CatalogueFile);
        var (read, catalogue) = (File.GetLastWriteTimeUtc(path), Read(path));
        return reload ? new Localizer(Current) : new Localizer(catalogue);

        IReadOnlyDictionary<string, string> Current()
        {
            var written = File.GetLastWriteTimeUtc(path);
            if (written != read) (catalogue, read) = (Read(path), written);
            return catalogue;
        }
    }

    private static Dictionary<string, string> Read(string path) => File.Exists(path)
        ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path)) ?? []
        : [];

    public static bool IsBulgarian => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "bg";

    /// <summary>The culture for month and day names: Bulgarian, or the invariant (English) names.</summary>
    public static CultureInfo DateCulture => IsBulgarian ? Bulgarian : CultureInfo.InvariantCulture;

    public string this[string key] => IsBulgarian && bg().TryGetValue(key, out var text) ? text : key;

    public string this[string format, params object?[] args] =>
        string.Format(CultureInfo.InvariantCulture, this[format], args);

    /// <summary>Arguments that are themselves LocalText (a food's error inside a sentence) are translated too.</summary>
    public string this[LocalText text] =>
        text.Args.Length == 0
            ? this[text.Format]
            : string.Format(CultureInfo.InvariantCulture, this[text.Format], text.Args.Select(a => a is LocalText inner ? this[inner] : a).ToArray());

    /// <summary>An amount of food in its unit: "250 g", or "250 ml" for a food from a per-100 ml label.</summary>
    public string Amount(decimal amount, Plate.Core.Domain.FoodUnit unit) =>
        unit == Plate.Core.Domain.FoodUnit.Millilitres ? this["{0} ml", amount.Kg()] : this["{0} g", amount.Kg()];

    /// <summary>A food's energy and protein per 100 of its unit, as search results and the change-food sheet show them.</summary>
    public string KcalProteinPerHundred(decimal kcal, decimal protein, bool perMillilitre) => perMillilitre
        ? this["{0} kcal, {1} g protein per 100 ml", Math.Round(kcal), protein.Kg(1)]
        : this["{0} kcal, {1} g protein per 100 g", Math.Round(kcal), protein.Kg(1)];

    /// <summary>The unit word on its own, beside an amount field.</summary>
    public string Unit(Plate.Core.Domain.FoodUnit unit) => unit == Plate.Core.Domain.FoodUnit.Millilitres ? this["ml"] : this["g"];

    /// <summary>"Per 100 g" or "Per 100 ml".</summary>
    public string PerHundred(Plate.Core.Domain.FoodUnit unit) => unit == Plate.Core.Domain.FoodUnit.Millilitres ? this["Per 100 ml"] : this["Per 100 g"];

    /// <summary>Text in one account's language where no request has set it, such as a notification.</summary>
    public T In<T>(Plate.Core.Domain.Language language, Func<Localizer, T> text)
    {
        var before = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = language == Plate.Core.Domain.Language.Bulgarian ? Bulgarian : CultureInfo.InvariantCulture;
        try
        {
            return text(this);
        }
        finally
        {
            CultureInfo.CurrentUICulture = before;
        }
    }

    /// <summary>Singular for 1, plural otherwise; the count fills {0}.</summary>
    public string Count(long n, string one, string other) => this[LocalText.Count(n, one, other)];

    /// <summary>Display name for an enum value (meals, muscles, goals): the English name is the key.</summary>
    public string Enum<T>(T value) where T : struct, System.Enum => this[Humanize(value.ToString())];

    /// <summary>"SeatedCableRow" style enum names to "Seated cable row".</summary>
    public static string Humanize(string name) =>
        string.Concat(name.Select((c, i) => i > 0 && char.IsUpper(c) ? " " + char.ToLowerInvariant(c) : c.ToString()));

    /// <summary>A food entry's name as shown: without a leading amount (older entries kept it), "Quick add" when empty.</summary>
    public string Entry(string description) =>
        string.IsNullOrWhiteSpace(description) ? this["Quick add"] : Plate.Core.Text.FoodText.StripAmount(description);

    /// <summary>
    /// The status shown beside an entry's name: the one saved with it ("boiled", in the language it was logged in), or
    /// raw or cooked as the food's database name says; null when neither says. A Bulgarian status agrees with the name
    /// it sits beside ("Ориз · варен", "Паста · варена"), also one saved before it did. A saved "raw" or "cooked" is
    /// translated too: OwnFoodService stores the plain word, whatever the language.
    /// </summary>
    public string? Status(string? saved, Plate.Core.Nutrition.FoodState fromFood, string? name) =>
        !string.IsNullOrWhiteSpace(saved) ? BulgarianAgreement.Agree(saved is "raw" or "cooked" ? this[saved] : saved, name) : State(fromFood, name);

    /// <summary>"raw" or "cooked" in the user's language, agreeing with <paramref name="name"/>; null for a food that is neither.</summary>
    public string? State(Plate.Core.Nutrition.FoodState state, string? name) => state switch
    {
        Plate.Core.Nutrition.FoodState.Raw => BulgarianAgreement.Agree(this["raw"], name),
        Plate.Core.Nutrition.FoodState.Cooked => BulgarianAgreement.Agree(this["cooked"], name),
        _ => null,
    };

    /// <summary>An entry's status: its own, or from the linked food when the query loaded it.</summary>
    public string? Status(Plate.Core.Domain.FoodLogEntry entry) =>
        Status(entry, entry.FoodItem is { } food ? Plate.Core.Nutrition.FoodStates.FromName(food.Name, food.NameBg) : default);

    /// <summary>
    /// The status to show with a name, or null when the name already says it. Only for display: a form keeps posting the
    /// whole status, since the name can still be edited.
    /// </summary>
    public static string? Beside(string? status, string? name) =>
        status is null || Plate.Core.Nutrition.FoodNaming.Repeats(name, status) ? null : status;

    /// <summary>The same with the linked food's state given.</summary>
    public string? Status(Plate.Core.Domain.FoodLogEntry entry, Plate.Core.Nutrition.FoodState fromFood) =>
        entry.Status == Plate.Core.Domain.FoodLogEntry.NoStatus ? null : Status(entry.Status, fromFood, Entry(entry.Description));

    /// <summary>Seeded exercises have English names that are translated; a user's own exercises keep their name.</summary>
    public string Exercise(Plate.Core.Domain.Exercise exercise) =>
        Exercise(exercise.Name, exercise.OwnerUserId is not null);

    public string Exercise(string name, bool isCustom) => isCustom ? name : this[name];

    /// <summary>A seeded exercise's name in the language the interface isn't in; null for a user's own exercise.</summary>
    public string? ExerciseInOtherLanguage(Plate.Core.Domain.Exercise exercise) =>
        exercise.OwnerUserId is not null ? null : IsBulgarian ? exercise.Name : bg().GetValueOrDefault(exercise.Name);

    /// <summary>"45 min" or "1 h 5 min" in the user's language.</summary>
    public string Duration(TimeSpan span) => span.TotalHours >= 1
        ? this["{0} h {1} min", (int)span.TotalHours, span.Minutes]
        : this["{0} min", Math.Max(0, span.Minutes)];

    public IReadOnlyDictionary<string, string> Catalogue => bg();
}
