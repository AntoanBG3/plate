using System.Text.RegularExpressions;
using Plate.Core.Nutrition;

namespace Plate.Web.Features.Food;

/// <summary>Product details that distinguish otherwise similar catalogue names in either language.</summary>
internal static partial class ProductVariants
{
    /// <summary>Brands people write as the name of the product type: "a can of coca-cola" is a cola.</summary>
    private static readonly Dictionary<string, string> BrandProducts = new()
    {
        ["coca cola"] = "cola", ["coke"] = "cola", ["pepsi"] = "cola", ["кока кола"] = "кола", ["пепси"] = "кола",
    };

    /// <summary>
    /// Brands and products the catalogue has in Latin letters, by how people write them in Cyrillic. Some are the name of
    /// a product and not its brand: Snickers is by Mars and Biscoff by Lotus.
    /// </summary>
    private static readonly Dictionary<string, string> CyrillicBrands = new()
    {
        ["кфс"] = "kfc", ["макдоналдс"] = "mcdonald's", ["линд"] = "lindt", ["линдт"] = "lindt", ["линдор"] = "lindor",
        ["милка"] = "milka", ["орео"] = "oreo", ["киндер"] = "kinder", ["нутела"] = "nutella", ["тоблерон"] = "toblerone",
        ["сникърс"] = "snickers", ["туикс"] = "twix", ["баунти"] = "bounty", ["марс"] = "mars", ["рафаело"] = "raffaello",
        ["бискоф"] = "biscoff", ["харибо"] = "haribo", ["хайнц"] = "heinz", ["хайнз"] = "heinz",
    };

    /// <summary>The text with its Cyrillic brands in Latin letters ("кфс крилца" as "kfc крилца"), or null when it has none.</summary>
    internal static string? WithLatinBrands(string text)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var latin = words.Select(w => CyrillicBrands.GetValueOrDefault(w.ToLowerInvariant().Trim(',', '.', '"', '„', '“'), w)).ToArray();
        return latin.SequenceEqual(words) ? null : string.Join(' ', latin);
    }

    /// <summary>
    /// The query names this food's brand, or a product known by its own name that the food's name has too. Only then does
    /// a shop product also go by its English name (<see cref="FoodMatch.Translation"/>): "dark toblerone" is "Черен шоколад
    /// Toblerone", but a bare "yogurt" isn't every yogurt in the shops.
    /// </summary>
    internal static bool Names(FoodMatch food, string query)
    {
        if (NamedBrand(food.Brand, query)) return true;
        var words = Words(query);
        return CyrillicBrands.Values.Any(mark => words.Contains(mark) && Words(food.NameBg ?? food.Name).Contains(mark));
    }

    /// <summary>The words to look a food up by: the product type for a brand that names one, otherwise the text itself.</summary>
    internal static string LookupName(string query) =>
        BrandProducts.TryGetValue(Normalise(query), out var product) ? product : query;

    /// <summary>Default cooking oil when no specific oil is named (SPEC 6.1).</summary>
    internal const string DefaultOilEn = "sunflower oil";
    internal const string DefaultOilBg = "слънчогледово олио";

    private static readonly HashSet<string> EnglishOilModifiers =
        ["a", "an", "the", "vegetable", "plant", "cooking", "frying", "baking", "neutral", "edible", "plain",
         "pure", "fresh", "raw", "refined", "unrefined", "organic", "bio", "table", "regular", "ordinary", "general"];

    private static readonly HashSet<string> EnglishOilUses = ["cooking", "frying", "baking", "salad", "salads"];

    private static readonly HashSet<string> EnglishLightQualifiers =
        ["vegetable", "plant", "cooking", "frying", "baking", "salad", "salads", "neutral"];

    private static readonly HashSet<string> BulgarianOilModifiers =
        ["растително", "растителното", "готварско", "готварското", "салатно", "салатното",
         "обикновено", "обикновеното", "рафинирано", "рафинираното", "нерафинирано", "нерафинираното",
         "чисто", "неутрално", "био", "органично", "свежо", "прясно", "натурално", "сурово"];

    private static readonly HashSet<string> BulgarianOilUses = ["готвене", "пържене", "печене", "салата", "салати"];

    [GeneratedRegex(@"(?<!\d)100\s*%")]
    private static partial Regex HundredPercent();

    /// <summary>
    /// True when the whole item names only an unspecified cooking oil: every non-empty name (and the Cyrillic reading,
    /// when searched) is an unspecified oil or already plain sunflower oil, and at least one is unspecified. Any named
    /// oil, spray, brand or Bulgarian "масло" (butter) in either field turns the default off everywhere.
    /// </summary>
    internal static bool IsUnspecifiedOil(ParsedFoodItem item, string? reading = null)
    {
        var names = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(item.NameEn)) names.Add(item.NameEn);
        if (!string.IsNullOrWhiteSpace(item.NameOriginal)) names.Add(item.NameOriginal);
        if (!string.IsNullOrWhiteSpace(reading)) names.Add(reading);
        if (names.Count == 0) return false;

        var hasUnspecified = false;
        foreach (var name in names)
        {
            if (IsUnspecifiedOil(name))
            {
                hasUnspecified = true;
            }
            else if (IsPlainSunflowerOil(name))
            {
                // Already plain sunflower oil in this field (e.g. "sunflower oil" / "олио").
            }
            else if (reading is not null && string.Equals(name, item.NameOriginal, StringComparison.OrdinalIgnoreCase)
                && IsUnspecifiedOil(reading))
            {
                // Latin transliteration ("olio") whose Cyrillic reading ("олио") was searched.
            }
            else
            {
                return false;
            }
        }

        return hasUnspecified;
    }

    /// <summary>
    /// When an item is not an unspecified oil overall, yet one of its two names is an unspecified oil and the other
    /// names something specific (e.g. "vegetable oil" / "зехтин", "oil" / "olive oil", "olive oil" / "олио"), returns
    /// the specific name alone so the generic side cannot pull in a wrong oil. Returns null otherwise.
    /// </summary>
    internal static string? SpecificOilName(ParsedFoodItem item, string? reading = null)
    {
        if (IsUnspecifiedOil(item, reading))
        {
            return null;
        }

        var enGeneric = !string.IsNullOrWhiteSpace(item.NameEn) && IsUnspecifiedOil(item.NameEn);
        var origGeneric = !string.IsNullOrWhiteSpace(item.NameOriginal) && IsUnspecifiedOil(item.NameOriginal);
        if (enGeneric && !origGeneric && !string.IsNullOrWhiteSpace(item.NameOriginal))
        {
            return item.NameOriginal;
        }

        if (origGeneric && !enGeneric && !string.IsNullOrWhiteSpace(item.NameEn))
        {
            return item.NameEn;
        }

        return null;
    }

    /// <summary>
    /// Bulgarian plant-oil names alternate between "олио" and "масло" across speakers and USDA translations
    /// ("кокосово олио" vs "Кокосово масло", "рапично масло" vs "Рапично олио (канола)"). Returns the swapped form
    /// for a multi-word Bulgarian oil phrase (never plain "масло", dairy "краве масло" or peanut butter), or null.
    /// </summary>
    internal static string? BulgarianOilAlternate(string query)
    {
        var words = Normalise(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length < 2 || words.Contains("краве") || (words.Contains("фъстъчено") && words[^1] == "масло"))
        {
            return null;
        }

        return words[^1] switch
        {
            "олио" => string.Join(' ', words[..^1]) + " масло",
            "масло" => string.Join(' ', words[..^1]) + " олио",
            _ => null,
        };
    }

    /// <summary>
    /// True when the query names an unspecified cooking oil ("oil", "vegetable oil", "cooking oil", "олио",
    /// "растително масло") without a specific plant, nut, animal, flavour, spray or brand. Plain Bulgarian "масло" is
    /// butter, not oil, and "light oil" alone is not treated as generic.
    /// </summary>
    internal static bool IsUnspecifiedOil(string query) =>
        MatchesOilPhrase(query, requireSunflower: false);

    private static bool IsPlainSunflowerOil(string query) =>
        MatchesOilPhrase(query, requireSunflower: true);

    private static bool MatchesOilPhrase(string query, bool requireSunflower)
    {
        var words = Normalise(HundredPercent().Replace(query, " ")).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length > 0 && (MatchesEnglishOil(words, requireSunflower) || MatchesBulgarianOil(words, requireSunflower));
    }

    private static bool MatchesEnglishOil(string[] words, bool requireSunflower)
    {
        var hasOil = false;
        var hasSunflower = false;
        var hasLight = false;
        var hasLightQualifier = false;

        for (var i = 0; i < words.Length; i++)
        {
            var w = words[i];
            if (w is "oil" or "oils")
            {
                hasOil = true;
                continue;
            }

            if (requireSunflower && w == "sunflower")
            {
                hasSunflower = true;
                hasLightQualifier = true;
                continue;
            }

            if (w == "light")
            {
                hasLight = true;
                continue;
            }

            if (w == "all" && i + 1 < words.Length && words[i + 1] == "purpose")
            {
                hasLightQualifier = true;
                i++;
                continue;
            }

            if (w == "for")
            {
                if (i + 1 >= words.Length || !EnglishOilUses.Contains(words[i + 1]))
                    return false;
                continue;
            }

            if (w is "or" or "and")
            {
                if (i == 0 || i + 1 >= words.Length
                    || !EnglishOilUses.Contains(words[i - 1])
                    || !EnglishOilUses.Contains(words[i + 1]))
                    return false;
                continue;
            }

            if (w is "salad" or "salads")
            {
                var afterFor = i > 0 && words[i - 1] == "for";
                var beforeOil = i + 1 < words.Length && words[i + 1] is "oil" or "oils";
                var beforeConj = i + 2 < words.Length && words[i + 1] is "or" or "and" && EnglishOilUses.Contains(words[i + 2]);
                var afterConj = i >= 2 && words[i - 1] is "or" or "and" && EnglishOilUses.Contains(words[i - 2]);
                if (!afterFor && !beforeOil && !beforeConj && !afterConj)
                    return false;
                hasLightQualifier = true;
                continue;
            }

            if (EnglishOilModifiers.Contains(w))
            {
                if (EnglishLightQualifiers.Contains(w))
                    hasLightQualifier = true;
                continue;
            }

            return false;
        }

        return hasOil && (!requireSunflower || hasSunflower) && (!hasLight || hasLightQualifier);
    }

    private static bool MatchesBulgarianOil(string[] words, bool requireSunflower)
    {
        var hasOlio = false;
        var hasMaslo = false;
        var hasVegetable = false;
        var hasSunflower = false;

        for (var i = 0; i < words.Length; i++)
        {
            var w = words[i];
            if (w is "олио" or "олиото")
            {
                hasOlio = true;
                continue;
            }

            if (w is "масло" or "маслото")
            {
                hasMaslo = true;
                continue;
            }

            if (requireSunflower && w is "слънчогледово" or "слънчогледовото")
            {
                hasSunflower = true;
                continue;
            }

            if (w == "за")
            {
                if (i + 1 >= words.Length || !BulgarianOilUses.Contains(words[i + 1]))
                    return false;
                i++;
                while (i + 2 < words.Length && words[i + 1] == "и" && BulgarianOilUses.Contains(words[i + 2]))
                {
                    i += 2;
                }
                continue;
            }

            if (BulgarianOilModifiers.Contains(w))
            {
                if (w is "растително" or "растителното")
                    hasVegetable = true;
                continue;
            }

            return false;
        }

        return requireSunflower ? hasSunflower && (hasOlio || hasMaslo) : hasOlio || (hasMaslo && hasVegetable);
    }

    /// <summary>
    /// The user's words appear in a USDA name only in its manufacturer field: "The COCA-COLA company, Minute Maid,
    /// Lemonade" is not a cola, and "COCA-COLA, POWERADE" is a sports drink. USDA gives the maker its own comma field,
    /// either named a company or as the first of two all-capital fields ("ABBOTT, ENSURE").
    /// </summary>
    internal static bool MatchesOnlyItsMaker(string name, string query)
    {
        var fields = name.Split(',').Select(f => f.Trim()).ToList();
        var maker = fields.Select((f, i) => i > 0 && (Company().IsMatch(f) || i + 1 < fields.Count && AllCapitals(f) && AllCapitals(fields[i + 1]))).ToList();
        if (!maker.Contains(true))
        {
            return false;
        }

        var wanted = Words(query);
        wanted.ExceptWith(NonIdentity);
        var makerWords = Words(string.Join(' ', fields.Where((_, i) => maker[i])));
        var productWords = Words(string.Join(' ', fields.Where((_, i) => !maker[i])));
        return wanted.Overlaps(makerWords) && !wanted.Overlaps(productWords);

        static bool AllCapitals(string field) => field.Count(char.IsLetter) >= 2 && field.Where(char.IsLetter).All(char.IsUpper);
    }

    [GeneratedRegex(@"\b(company|inc|corp|corporation|llc)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Company();

    // Compare a branded product on its remaining food words. A matching manufacturer alone cannot identify the item.
    internal static bool Compatible(string name, string? brand, string query)
    {
        var typedBrand = BrandWords(brand, query);
        if (typedBrand.Count == 0) return true;
        var brandWords = Words(brand!);
        // Variants can be two words ("fat free", "без захар"), so they go from the text before it is split.
        var identity = Words(Variants.Aggregate(Percentage().Replace(query, " "), (text, variant) => variant.Replace(text, " ")));
        identity.ExceptWith(brandWords);
        identity.ExceptWith(typedBrand);
        identity.ExceptWith(NonIdentity);
        identity.RemoveWhere(w => Variants.Any(variant => variant.IsMatch(w)) || Plate.Core.Nutrition.FoodStates.Stated(w));
        var food = Words(name);
        return identity.Count == 0 ? brandWords.IsSubsetOf(food) : identity.IsSubsetOf(food);
    }

    private static readonly HashSet<string> NonIdentity =
        ["from", "with", "by", "of", "and", "от", "с", "със", "и", "на", "plain", "натурално"];

    /// <summary>
    /// The query names the brand, spaces aside: "кроасан 7days" names "7 Days" and "7 days" names "7Days" (QA 2026-11-24
    /// M3: the 7 Days croissants got no brand credit for "7days").
    /// </summary>
    internal static bool NamedBrand(string? brand, string query) => BrandWords(brand, query).Count > 0;

    /// <summary>
    /// The food's name ends in its maker, as in "Айран, Верея" / "Ayran, Vereya", and the query doesn't name that maker
    /// in either spelling.
    /// </summary>
    internal static bool UnnamedMaker(string name, string? nameBg, string? brand, string query)
    {
        if (string.IsNullOrWhiteSpace(brand) || !(EndsInBrand(nameBg) || EndsInBrand(name)))
        {
            return false;
        }

        return !NamedBrand(brand, query) && !NamedBrand(LastField(name), query) && !NamedBrand(LastField(nameBg), query);

        bool EndsInBrand(string? text) => LastField(text) is { } field && Normalise(field) == Normalise(brand!);

        static string? LastField(string? text) => text?.LastIndexOf(',') is { } comma and > 0 ? text[(comma + 1)..] : null;
    }

    /// <summary>The query's words that write the brand, together or apart; none when it doesn't name it.</summary>
    private static HashSet<string> BrandWords(string? brand, string query)
    {
        if (string.IsNullOrWhiteSpace(brand) || Normalise(brand).Replace(" ", "") is not { Length: > 0 } key)
        {
            return [];
        }

        var words = Normalise(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < words.Length; i++)
        {
            var run = "";
            for (var j = i; j < words.Length && run.Length < key.Length; j++)
            {
                run += words[j];
                if (run == key)
                {
                    return words[i..(j + 1)].ToHashSet();
                }
            }
        }

        return [];
    }

    // Every explicitly named brand includes a whole query token. The brand GIN index supports %> in this direction.
    internal static string[] BrandTokens(string query) => Words(query).ToArray();

    private static HashSet<string> Words(string text) => Normalise(text).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
    private static string Normalise(string text) => Separator().Replace(text.ToLowerInvariant(), " ").Trim();

    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex Separator();

    // Use equivalent words in both languages. Each pattern matches an explicit variant, including Bulgarian endings.
    private static readonly Regex[] Variants = new[]
    {
        @"fried|пържен[аои]?", @"grilled|на скара", @"smoked|пушен[аои]?",
        @"fat[- ]free|nonfat|обезмаслен[аои]?", @"reduced[- ]fat|low[- ]?fat|нискомаслен[аои]?",
        @"sugar[- ]free|zero|diet|без захар|зеро", @"vanilla|ванили[яа]|ванилов[аои]?",
        @"strawberry|strawberries|ягод[аи]|ягодов[аои]?", @"chocolate|шоколад|шоколадов[аои]?",
    }.Select(pattern => new Regex(@"(?<!\p{L})(?:" + pattern + @")(?!\p{L})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled)).ToArray();

    [GeneratedRegex(@"(?<![\d.,])(\d{1,3}(?:[.,]\d{1,3})?)\s*%")]
    private static partial Regex Percentage();

    internal static double Adjustment(string name, string? brand, string query)
    {
        double score = NamedBrand(brand, query) && Compatible(name, brand, query) ? 0.45 : 0;
        foreach (var variant in Variants)
        {
            if (!variant.IsMatch(name)) continue;
            score += variant.IsMatch(query) ? 0.25 : -0.25;
        }
        var wanted = Percentage().Match(query);
        var listed = Percentage().Match(name);
        if (wanted.Success && listed.Success)
        {
            var requestedValue = decimal.Parse(wanted.Groups[1].Value.Replace(',', '.'), System.Globalization.CultureInfo.InvariantCulture);
            var candidateValue = decimal.Parse(listed.Groups[1].Value.Replace(',', '.'), System.Globalization.CultureInfo.InvariantCulture);
            score += requestedValue == candidateValue ? 0.5 : -0.5;
        }
        return score;
    }
}
