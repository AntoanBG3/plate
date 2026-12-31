using System.Text.RegularExpressions;

namespace Plate.Core.Nutrition;

/// <summary>
/// Whether a food's name says it is raw or cooked, for the status shown with an entry's name and the matcher's ranking
/// (SPEC 6.1). Whole words only, so "strawberry" is not raw and "uncooked" is.
/// </summary>
public static partial class FoodStates
{
    private static readonly HashSet<string> RawWords = ["raw", "uncooked"];

    private static readonly HashSet<string> CookedWords =
        ["cooked", "boiled", "roasted", "grilled", "baked", "fried", "broiled", "steamed", "stewed", "braised",
         "poached", "scrambled", "microwaved", "sauteed", "rotisserie", "barbecued", "bbq"];

    // Bulgarian adjectives change their ending with gender and number ("варен", "варено", "варени").
    private static readonly char[] WordSeparators = [' ', ',', '(', ')', '-', '/', '.', ';', ':'];
    private static readonly string[] AdjectiveEndings = ["", "а", "о", "и", "ият", "ия", "ата", "ото", "ите"];

    private static bool HasAdjective(IEnumerable<string> stems, string word) =>
        stems.Any(stem => word.StartsWith(stem, StringComparison.Ordinal) && AdjectiveEndings.Contains(word[stem.Length..]));

    private static readonly string[] RawStemsBg = ["суров"];

    private static readonly string[] CookedStemsBg = ["варен", "сварен", "печен", "изпечен", "запечен", "пържен", "задушен", "сготвен", "готвен"];

    private static readonly string[] CookedPhrasesBg = ["на скара", "на грил", "на фурна", "на пара"];

    // Dry staples that take up water when cooked, so 150 g is about 195 kcal cooked or 548 kcal dry for white rice.
    private static readonly string[] StaplesEn = ["rice", "pasta", "spaghetti", "macaroni", "penne", "noodle", "oat", "oatmeal", "bulgur", "quinoa", "couscous", "buckwheat", "lentil", "bean", "chickpea", "barley", "millet"];

    private static readonly string[] StaplesBg = ["ориз", "паста", "спагет", "макарон", "нудл", "овес", "булгур", "киноа", "кус", "елда", "леща", "боб", "нахут", "ечемик", "просо"];

    // Foods made from a staple that are eaten as they are: no cooked and dry versions to choose between.
    private static readonly string[] MadeFrom = ["cake", "cakes", "cracker", "crackers", "flour", "milk", "drink", "chips", "puffed", "flakes", "bran", "cereal", "pudding", "soup", "salad", "bar", "bars",
        "paste", "sauce", "vinegar", "сос", "оцет", "торта", "пасти", "оризовки", "брашно", "мляко", "напитка", "крекери", "вафли", "чипс", "пудинг", "супа", "чорба", "салата", "яхния", "барче", "мюсли", "попара"];

    // Words in what the user typed that say the weight is dry, beside the raw ones.
    private static readonly string[] DryWords = ["dry", "uncooked", "сух", "суха", "сухи", "сухо", "неварен", "неварена", "неварено", "неварени"];

    // Poultry cuts and plain ground meats people weigh either before or after cooking, which loses water and fat:
    // 200 g of chicken breast is about 240 kcal weighed raw and 330 kcal weighed cooked (QA 2026-11-24 M7), and
    // 100 g of 80/20 ground beef goes from ~18 g protein raw to ~27 g cooked (feedback #14).
    // Each is (the cut, words for the animal, words for the part); Bulgarian ones are word beginnings.
    private static readonly (string Cut, string[] Animal, string[] Part)[] MeatsEn =
    [
        // Thigh first, so a thigh fillet is a thigh.
        ("chicken thigh", ["chicken"], ["thigh", "thighs"]),
        ("chicken breast", ["chicken"], ["breast", "breasts", "fillet", "fillets"]),
        ("turkey breast", ["turkey"], ["breast", "breasts", "fillet", "fillets"]),
    ];

    private static readonly (string Cut, string[] Animal, string[] Part)[] MeatsBg =
    [
        ("chicken thigh", ["пилешк", "пиле"], ["бут"]),
        ("chicken breast", ["пилешк", "пиле"], ["филе", "гърд"]),
        ("turkey breast", ["пуешк", "пуйка"], ["филе", "гърд"]),
    ];

    private static readonly (string Cut, string[] AnimalEn, string[] AnimalBg)[] GroundMeats =
    [
        ("ground beef", ["beef"], ["телешк", "говежд"]),
        ("ground pork", ["pork"], ["свинск"]),
        ("ground turkey", ["turkey"], ["пуешк", "пуйк"]),
        ("ground chicken", ["chicken"], ["пилешк", "пиле"]),
        ("ground lamb", ["lamb"], ["агнешк"]),
    ];

    private static readonly HashSet<string> GroundWordsEn = ["ground", "mince", "minced"];
    private static readonly HashSet<string> GroundWordsBg = ["кайма", "каймата"];

    // Products and dishes made from the cut, which are eaten as they are: deli meat, breaded pieces, patties, loaves, sandwiches.
    private static readonly string[] NotACutEn = ["breaded", "breading", "batter", "flour", "nugget", "nuggets", "patty", "patties", "loaf", "meatloaf",
        "burger", "burgers", "meatball", "meatballs", "sandwich", "sub", "salad", "soup", "roll", "deli", "sliced", "luncheon", "smoked",
        "prepackaged", "sausage", "ham", "frankfurter", "fast", "foods", "babyfood", "pie", "pizza", "taco", "nachos", "lasagna", "spaghetti", "sauce", "chili", "extender"];

    private static readonly string[] NotACutBg = ["панир", "сандвич", "салата", "супа", "роле", "руло", "нарязан", "слайс", "пушен", "шунка", "деликатес", "кренвирш",
        "наденица", "хапки", "бургер", "трамезини", "пица", "дюнер", "баница", "пай", "крокет", "кюфте", "тако", "начос", "лазаня", "спагети", "сос", "принцес", "добавка", "пълнител"];

    /// <summary>The English word that names the staple in <paramref name="name"/> ("rice" for "basmati rice"), or null when it isn't one.</summary>
    public static string? Staple(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var words = name.ToLowerInvariant().Split(WordSeparators, StringSplitOptions.RemoveEmptyEntries);
        if (words.Any(MadeFrom.Contains)
            || words.Contains("паста") && words.Any(w => w is "суха" or "доматена" or "маслинова" or "ядкова" or "шоколадова" or "фъстъчена" or "лешникова" or "крем")
            || words.Any(w => w is "beans" or "bean") && words.Any(w => w is "green" or "snap" or "string")
            || words.Contains("боб") && words.Any(w => w is "зелен" or "зелени"))
        {
            return null;
        }

        foreach (var w in words)
        {
            var en = StaplesEn.FirstOrDefault(s => w == s || w == s + "s" || w == s + "es");
            if (en is not null)
            {
                return en is "spaghetti" or "macaroni" or "penne" or "noodle" ? "pasta" : en is "oatmeal" ? "oat" : en;
            }

            var bg = Array.FindIndex(StaplesBg, s => w.StartsWith(s, StringComparison.Ordinal));
            if (bg >= 0)
            {
                return bg switch { 0 => "rice", 1 or 2 or 3 or 4 => "pasta", 5 => "oat", 6 => "bulgur", 7 => "quinoa", 8 => "couscous", 9 => "buckwheat", 10 => "lentil", 11 => "bean", 12 => "chickpea", 13 => "barley", _ => "millet" };
            }
        }

        return null;
    }

    /// <summary>
    /// A staple food's state from its name, or else from its energy: dry grains and pasta have 300 to 380 kcal per 100 g
    /// and cooked ones 100 to 200, so a product named "Ориз Басмати" at 357 kcal is dry.
    /// A name and an energy that disagree ("Lentils, raw" at 105 kcal, a reference row with cooked values) give no state.
    /// </summary>
    public static FoodState OfStaple(string? name, string? nameBg, decimal kcalPer100g)
    {
        var byEnergy = kcalPer100g >= 250 ? FoodState.Raw : kcalPer100g is > 0 and <= 200 ? FoodState.Cooked : FoodState.NotApplicable;
        var byName = FromName(name, nameBg);
        return byName == FoodState.NotApplicable ? byEnergy
            : byEnergy == FoodState.NotApplicable || byEnergy == byName ? byName
            : FoodState.NotApplicable;
    }

    /// <summary>
    /// The poultry cut or plain ground meat <paramref name="name"/> is ("chicken breast" for "пилешко филе",
    /// "ground beef" for "Beef, ground, 80% lean meat / 20% fat, raw"), or null when it isn't one, mixes animals
    /// ("Beef and pork, ground, raw"), or is a product made from it (deli slices, patties, loaf, breaded pieces).
    /// </summary>
    public static string? Meat(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var words = name.ToLowerInvariant().Split(WordSeparators, StringSplitOptions.RemoveEmptyEntries);
        if (words.Any(NotACutEn.Contains) || words.Any(w => NotACutBg.Any(w.StartsWith)))
        {
            return null;
        }

        if (words.Any(GroundWordsEn.Contains) || words.Any(GroundWordsBg.Contains))
        {
            string? matched = null;
            foreach (var (cut, animalEn, animalBg) in GroundMeats)
            {
                if (words.Any(animalEn.Contains) || words.Any(w => animalBg.Any(w.StartsWith)))
                {
                    if (matched is not null)
                    {
                        return null;
                    }

                    matched = cut;
                }
            }

            if (matched is not null)
            {
                return matched;
            }
        }

        foreach (var (cut, animal, part) in MeatsEn)
        {
            if (words.Any(animal.Contains) && words.Any(part.Contains))
            {
                return cut;
            }
        }

        foreach (var (cut, animal, part) in MeatsBg)
        {
            if (words.Any(w => animal.Any(w.StartsWith)) && words.Any(w => part.Any(w.StartsWith)))
            {
                return cut;
            }
        }

        return null;
    }

    public static bool IsGroundMeat(string? cut) =>
        cut is not null && cut.StartsWith("ground ", StringComparison.Ordinal);

    // What a plain cut's name may say beside the animal and the part; Bulgarian ones are word beginnings.
    private static readonly HashSet<string> CutDetails = ["meat", "boneless", "skinless", "skin", "bone", "lean", "fat", "free", "fresh", "frozen", "only", "with", "without", "and", "no", "in", "on", "off", "без", "с", "със", "и"];
    private static readonly string[] CutDetailsBg = ["месо", "обезкост", "кост", "кожа", "мазнин", "масленост", "обезмаслен", "постн", "прясн", "пресн", "пресен", "охладен", "замразен"];

    /// <summary>
    /// The name is a cut or a ground meat (<see cref="Meat"/>) and nothing more: "Chicken breast, boneless" and "Телешка
    /// кайма 20% мазнини", but not "Chicken breast curry" or "Пилешко филе по ловджийски", which are dishes, nor a brand's.
    /// </summary>
    public static bool IsPlainMeat(string? name)
    {
        return Meat(name) is not null && name!.ToLowerInvariant().Split(WordSeparators, StringSplitOptions.RemoveEmptyEntries).All(IsPartOfTheCut);

        static bool IsPartOfTheCut(string word) =>
            !word.Any(char.IsLetter) || Stated(word) || CutDetails.Contains(word) || GroundWordsEn.Contains(word) || GroundWordsBg.Contains(word)
            || MeatsEn.Any(m => m.Animal.Contains(word) || m.Part.Contains(word)) || GroundMeats.Any(m => m.AnimalEn.Contains(word))
            || CutDetailsBg.Concat(MeatsBg.SelectMany(m => m.Animal.Concat(m.Part))).Concat(GroundMeats.SelectMany(m => m.AnimalBg))
                .Any(start => word.StartsWith(start, StringComparison.Ordinal));
    }

    /// <summary>
    /// The lean percentage named on a ground meat ("80% lean", "80/20", "20% fat", "20% мазнини" -> 80;
    /// "fat free" / "обезмаслена" -> 100), or null when unspecified.
    /// </summary>
    public static int? LeanPercent(string? name, string? nameBg = null) =>
        ParseLeanPercent(name) ?? ParseLeanPercent(nameBg);

    private static int? ParseLeanPercent(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var lower = text.ToLowerInvariant();
        if (lower.Contains("fat free") || lower.Contains("fat-free") || lower.Contains("обезмаслен"))
        {
            return 100;
        }

        var leanMatch = LeanPctRegex().Match(lower);
        if (leanMatch.Success && int.TryParse(leanMatch.Groups[1].Value, out var lean) && lean is >= 65 and <= 99)
        {
            return lean;
        }

        var ratioMatch = LeanRatioRegex().Match(lower);
        if (ratioMatch.Success
            && int.TryParse(ratioMatch.Groups[1].Value, out var a)
            && int.TryParse(ratioMatch.Groups[2].Value, out var b)
            && a + b == 100 && a is >= 65 and <= 99)
        {
            return a;
        }

        var fatMatch = FatPctRegex().Match(lower);
        if (fatMatch.Success && int.TryParse(fatMatch.Groups[1].Value, out var fat) && fat is >= 1 and <= 35)
        {
            return 100 - fat;
        }

        return null;
    }

    [GeneratedRegex(@"\b(\d{2})\s*%\s*lean\b")]
    private static partial Regex LeanPctRegex();

    [GeneratedRegex(@"\b(\d{2})\s*/\s*(\d{1,2})\b")]
    private static partial Regex LeanRatioRegex();

    [GeneratedRegex(@"\b(\d{1,2})\s*%\s*(?:fat\b|мазнини\b)")]
    private static partial Regex FatPctRegex();

    /// <summary>A poultry cut's state from its names; a plain cut that says neither ("Пилешко филе") is sold raw.</summary>
    public static FoodState OfMeat(string? name, string? nameBg) =>
        FromName(name, nameBg) is var state && state != FoodState.NotApplicable ? state : FoodState.Raw;

    /// <summary>
    /// What the user typed says the meat was weighed raw ("суров", "raw"). A cooking word ("на скара", "grilled") says
    /// how it was made, not when it was weighed, so it doesn't count.
    /// </summary>
    public static bool StatesRaw(string? typed) => Of(typed) == FoodState.Raw;

    /// <summary>
    /// The parser's English name says the weight is dry ("basmati rice, dry" for "ориз басмати 80г сух"), which it
    /// sometimes keeps when it drops the word from the original name (QA 2026-11-24 L1). Only dry words count: the parser
    /// adds its own cooked reading of rice to the English name, so a cooking word there says nothing about the user.
    /// </summary>
    public static bool SaysDry(string? nameEn) =>
        (nameEn ?? "").ToLowerInvariant().Split(WordSeparators, StringSplitOptions.RemoveEmptyEntries).Any(w => w is "dry" or "uncooked");

    /// <summary>What the user typed says whether the weight is raw (or dry) or cooked: "150 г сварен ориз", "80 g dry pasta".</summary>
    public static bool Stated(string? typed) => StatedState(typed) != FoodState.NotApplicable;

    /// <summary>
    /// The state explicitly stated by what the user typed (or a dry word in the parser's English name): Raw/dry, Cooked,
    /// or NotApplicable when neither was stated.
    /// </summary>
    public static FoodState StatedState(string? typed, string? nameEn = null)
    {
        if (SaysDry(nameEn)
            || (typed ?? "").ToLowerInvariant().Split(WordSeparators, StringSplitOptions.RemoveEmptyEntries).Any(DryWords.Contains))
        {
            return FoodState.Raw;
        }

        return FromName(typed);
    }

    /// <summary>The first name that says a state wins; a name that says both ("Apples, raw, without skin, cooked, boiled") is cooked.</summary>
    public static FoodState FromName(string? name, string? nameBg = null)
    {
        var state = Of(name);
        return state == FoodState.NotApplicable ? Of(nameBg) : state;
    }

    private static FoodState Of(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return FoodState.NotApplicable;
        }

        var lower = name.ToLowerInvariant();
        var words = lower.Split(WordSeparators, StringSplitOptions.RemoveEmptyEntries);
        if (words.Any(CookedWords.Contains) || words.Any(w => HasAdjective(CookedStemsBg, w))
            || CookedPhrasesBg.Any(p => (" " + string.Join(' ', words) + " ").Contains(" " + p + " ")))
        {
            return FoodState.Cooked;
        }

        return words.Any(RawWords.Contains) || words.Any(w => HasAdjective(RawStemsBg, w)) ? FoodState.Raw : FoodState.NotApplicable;
    }
}
