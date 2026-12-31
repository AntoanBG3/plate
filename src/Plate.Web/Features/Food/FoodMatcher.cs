using Microsoft.Extensions.Caching.Memory;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Core.Text;

namespace Plate.Web.Features.Food;

public enum Confidence
{
    Low,
    Medium,
    High,
}

/// <summary>One row of the confirmation list shown after parsing text. Nothing is saved until the user confirms.</summary>
/// <param name="Description">The row's name: the matched food's (or a short name for it), or what the user typed for an estimate.</param>
/// <param name="MatchedName">The matched food's database name in the account's language.</param>
/// <param name="MatchedNameEn">The matched food's English name when <paramref name="MatchedName"/> is Bulgarian.</param>
/// <param name="Typed">What the user wrote for this food, without the amount.</param>
/// <param name="State">Raw or cooked: from the matched food's names, or the parser's reading for an estimate.</param>
/// <param name="Status">
/// How the food is, shown beside its name ("boiled", "dried"): the namer's for a matched food, the parser's preparation for an
/// estimate. When null the view shows <paramref name="State"/>.
/// </param>
/// <param name="Usual">Matched through the account's usual food for these words (SPEC 6.1 step 1).</param>
/// <param name="Count">
/// The count the text gave instead of a weight, kept so the row's grams can follow when another food is picked for it.
/// </param>
/// <param name="EstimateModel">The estimator model whose values the row has; null for a database food or the parser's own estimate.</param>
/// <param name="Liquid">The parser read it as a drink (<see cref="ParsedFoodItem.Liquid"/>): its amount is in ml, 1 ml taken as 1 g on a food stored per 100 g.</param>
public record ConfirmItem(
    string Description,
    decimal Grams,
    Per100g Per100,
    int? FoodItemId,
    string? MatchedName,
    Confidence Confidence,
    IReadOnlyList<LocalText> Notes,
    string? MatchModel = null,
    string Typed = "",
    FoodState State = FoodState.NotApplicable,
    string? MatchedNameEn = null,
    string? Status = null,
    bool Usual = false,
    CountedAmount? Count = null,
    StateChoice? Choice = null,
    bool Own = false,
    string? EstimateModel = null,
    bool AmountGuessed = false,
    bool Liquid = false);

/// <summary>
/// The cooked-or-dry question for a weighed staple (SPEC 6.1 step 4): the row's food is in <paramref name="Current"/> state,
/// and <paramref name="Other"/> is the same staple the other way. Stored with the run's rows (ResolvedRow), so the names are fixed.
/// </summary>
public record StateChoice(
    [property: System.Text.Json.Serialization.JsonPropertyName("current")] FoodState Current,
    [property: System.Text.Json.Serialization.JsonPropertyName("other")] ChoiceFood Other);

/// <summary>A food the cooked-or-dry question can switch a row to.</summary>
public record ChoiceFood(
    [property: System.Text.Json.Serialization.JsonPropertyName("id")] int Id,
    [property: System.Text.Json.Serialization.JsonPropertyName("name")] string Name,
    [property: System.Text.Json.Serialization.JsonPropertyName("per100")] Per100g Per100,
    [property: System.Text.Json.Serialization.JsonPropertyName("state")] FoodState State);

/// <summary>A count the text gave ("две", "half a"), of pieces, packs or servings. Stored with the run's rows (ResolvedRow), so the names are fixed.</summary>
public record CountedAmount(
    [property: System.Text.Json.Serialization.JsonPropertyName("units")] decimal Units,
    [property: System.Text.Json.Serialization.JsonPropertyName("of")] CountUnit Of);

/// <summary>How one item was matched, kept with the parse run for feedback (SPEC 11): the ranking's top candidates and the decider's answer.</summary>
/// <param name="DeciderModel">The decision model that answered for this parse, even where its answer was not used.</param>
public record MatchTrace(IReadOnlyList<TraceCandidate> Top, bool Asked, int? DeciderPick, decimal? DeciderConfidence, string? DeciderModel = null);

/// <summary>
/// What the matcher saw for one item, for the benchmark: Rank's whole grouped pool, what the ranking says about its top
/// food (<paramref name="Reason"/>), and which path chose the row (<paramref name="Outcome"/>).
/// </summary>
public record RankingInspection(IReadOnlyList<FoodMatch> Pool, string Reason, string Outcome);

public record TraceCandidate(int Id, string Name, double Score, bool Own);

/// <summary>
/// Turns parsed foods into database foods: the model reads the text, the database supplies the numbers (SPEC 6.1).
/// A decider (the decision model picked in the admin area) chooses from a trigram shortlist when one is set up; its "none" counts only when it is sure or
/// Rank's top pick is weak, and a pick it is barely sure of leaves a strong top pick of Rank's standing and is no
/// match otherwise. Anything it doesn't decide falls back to Rank's top pick. Without <paramref name="repeat"/> (the evaluation with --no-history), no usual
/// foods or last amounts are used, so the parser and matcher are measured alone.
/// </summary>
public partial class FoodMatcher(FoodItemService foods, IFoodMatchDecider decider, RepeatLoggingService? repeat = null, IMemoryCache? cache = null)
{
    private static readonly TimeSpan CounterpartCacheTtl = TimeSpan.FromMinutes(5);

    private sealed record CounterpartCacheKey(bool IsMeat, string Kind, FoodState State, int? LeanPercent);
    private const double MatchThreshold = 0.5;
    private const double HighConfidence = 0.8;
    private const int ShortlistSize = 50;
    private const double ShortlistThreshold = 0.3;

    /// <summary>How many of the ranking's best foods the decider always sees, whatever their text similarity.</summary>
    private const int ShortlistBest = 10;
    private const int TraceSize = 5;

    /// <summary>A "none" below this falls back to Rank (pre-registered in the Phase 0b evaluation).</summary>
    internal const decimal NoneGate = 0.9m;

    /// <summary>The lowest decider confidence promoted to High ("Database") without needing "Check match".</summary>
    internal const decimal HighPickConfidence = 0.75m;

    /// <summary>
    /// A pick below this is a guess: the item gets the AI estimate instead (feedback #7-#10: Lidl pastries matched a
    /// breakfast pizza and tea biscuits at 0.22 and 0.23; the lowest pick users kept was 0.34).
    /// </summary>
    internal const decimal PickFloor = 0.3m;

    /// <summary>
    /// After an unsure "none", Rank's top pick stands only from this score; below it the AI estimate is the honest answer
    /// (feedback #7: a SUBWAY steak sandwich at 0.52 for a Lidl pastry; the lowest fallback users kept was 1.2).
    /// </summary>
    internal const double NoneFallbackFloor = 0.8;

    /// <summary>
    /// After a pick below <see cref="PickFloor"/>, Rank's top pick stands only from this score. The decider spreads its
    /// confidence over near-identical rows (five "Лютеница" rows ranked at 1.70 drew a pick at 0.14), while the Lidl
    /// misses ranked at 0.52 to 0.86; the lowest fallback users kept was 1.2.
    /// </summary>
    internal const double UnsurePickFallbackFloor = 1.2;

    private static readonly string[] CookedWords = ["cooked", "boiled", "roasted", "grilled", "baked", "fried", "broiled", "steamed", "stewed", "braised"];

    // USDA entries that are rarely what someone means by a plain food name.
    private static readonly string[] Niche = ["babyfood", "restaurant", "fast food", "fast foods", "school lunch", "infant", "breaded", "with ", "mix", "flour", "juice", "chips", "glutinous", "dehydrated", "dried", "powder", "canned", "frozen",
        // Deli and rotisserie meat: "chicken breast, grilled" became a deli roll (QA 2026-11-24 M7).
        "deli", "luncheon", "prepackaged", "rotisserie", ", roll,",
        ", skin,", "skin only", "peel", // the skin of a potato or fruit, eaten on its own
        "meat and skin", // chicken breast or thigh means the meat unless skin is said
        "plant-based", "vegetarian", "vegan", "meatless", "imitation", "substitute",
        "растителен", "вегетариан", "веган", "заместител",
        // The same niches in the Bulgarian names (the English ones above don't appear in them).
        "консерв", "замразен", "сушен", "на прах", "бебешк", "ресторант", "панир", "с кожа"];

    // How USDA names what the industry took out of a food, which nobody does at home.
    private static readonly string[] Lightened = ["diet", "free", "reduced", "low "];

    /// <param name="Reading">The Cyrillic reading of a name typed in Latin letters, when it was searched too (<see cref="BulgarianLatin"/>).</param>
    /// <param name="Stripped">The item as it was matched when that isn't as typed: without cutting words or "home-made", or read as Cyrillic.</param>
    /// <param name="Default">The food the item's bare everyday word means (<see cref="EverydayFoods"/>), or the account's own of that name; it leads <paramref name="Ranked"/>.</param>
    /// <param name="Vague">The item is only a word no single food stands for ("салата"): it becomes an estimate, unless the decider picks one of the account's own dishes of that kind, which are then its whole shortlist.</param>
    /// <param name="RuledOut">The best food as written is another thing than the item's everyday word ("Оризови крекери, натурални" for "натурално ориз"), so it doesn't count when nothing better was found either. Nor does anything for a drink whose everyday word is only a powder.</param>
    private sealed record Candidates(ParsedFoodItem Item, FoodMatch? Usual, List<(FoodMatch Food, double Score)> Ranked, List<FoodMatch> Shortlist,
        string? Reading = null, ParsedFoodItem? Stripped = null, FoodMatch? Default = null, bool Vague = false, bool RuledOut = false,
        FoodMatch? ExcludedSource = null)
    {
        // The oil rules read the same names as the ranking and Identity: "нарязано олио" is an unspecified oil once
        // the retry has dropped the cutting word, not before.
        public bool UnspecifiedOil => ProductVariants.IsUnspecifiedOil(Stripped ?? Item, Reading is null ? null : EverydayFoods.Plain(Reading));
        public string? SpecificOil => ProductVariants.SpecificOilName(Stripped ?? Item, Reading);
        public (FoodMatch Food, double Score)? Best => Ranked.Count == 0 ? null : Ranked[0];
        private IdentityEvidence Evidence { get; } = Identity(Stripped ?? Item, Ranked, Reading);
        public bool Supported => Default is not null || !RuledOut && Evidence is IdentityEvidence.Complete or IdentityEvidence.PartialWithLead;
        public string RankingReason => Vague ? "vague word" : Default is not null ? Default.Own ? "own food of that name" : "everyday default" : RuledOut ? "not what the everyday word means" : Evidence switch
        {
            IdentityEvidence.Empty => "no candidates",
            IdentityEvidence.Complete => "food identity matched",
            IdentityEvidence.PartialWithLead => "food identity supported by runner-up margin",
            _ => "insufficient food identity",
        };
    }

    /// <param name="trace">When given, receives one <see cref="MatchTrace"/> per item.</param>
    /// <param name="nearby">When given, receives the closest database foods per item, for the estimator (SPEC 6.1 step 6).</param>
    public async Task<List<ConfirmItem>> ResolveAsync(string text, IEnumerable<ParsedFoodItem> parsed, CancellationToken ct, List<MatchTrace>? trace = null,
        List<RankingInspection>? inspectRanking = null, List<IReadOnlyList<NearbyFood>>? nearby = null)
    {
        var items = parsed.ToList();
        var usual = repeat is null ? [] : await repeat.UsualMatchesAsync(items, ct);
        var askModel = items.Count > 0 && await decider.IsEnabledAsync(ct);
        var rankDepth = inspectRanking is not null ? int.MaxValue : trace is null && nearby is null ? 2 : TraceSize;
        // Group all ranking queries (0.5 threshold) before all shortlist queries (0.3 threshold) inside one read scope
        // so Postgres opens one transaction and sets word_similarity_threshold at most twice per parse (and closes it
        // before calling the external decider).
        var candidates = items.Count == 0
            ? new List<Candidates>()
            : await foods.RunInSearchScopeAsync(async () =>
            {
                var list = new List<Candidates>(items.Count);
                var everyday = await foods.SharedByNameAsync(items.Where((_, i) => !usual.ContainsKey(i))
                    .SelectMany(MentionedEveryday).SelectMany(r => r.Foods), ct);
                for (var i = 0; i < items.Count; i++)
                {
                    list.Add(await RankCandidatesAsync(items[i], usual.GetValueOrDefault(i), rankDepth, askModel, everyday, ct));
                }

                if (askModel)
                {
                    for (var i = 0; i < list.Count; i++)
                    {
                        var local = list[i];
                        if (local.Usual is not null || local.Vague || local.Supported && local.Best is { Food.Own: true })
                        {
                            continue;
                        }

                        list[i] = await WithShortlistAsync(local, everyday, ct);
                    }
                }

                return list;
            }, ct);

        // Every item is context for the model, including foods already decided locally.
        var decisions = candidates.Any(c => c.Shortlist.Count > 0)
            ? await decider.DecideAsync(text, candidates.Select(c => new MatchQuestion(Asked(c), c.Shortlist.Select(Candidate).ToList())).ToList(), ct)
            : null;
        var result = new List<ConfirmItem>(items.Count);
        for (var i = 0; i < candidates.Count; i++)
        {
            var row = candidates[i];
            var decision = row.Shortlist.Count > 0 ? decisions?.Items.ElementAtOrDefault(i) : null;
            trace?.Add(new MatchTrace(
                row.Ranked.Take(TraceSize).Select(t => new TraceCandidate(t.Food.Id, t.Food.DisplayName, Math.Round(t.Score, 3), t.Food.Own)).ToList(),
                row.Shortlist.Count > 0 && decisions is not null, decision?.FoodItemId, decision?.Confidence, decisions?.Model));
            var (chosen, outcome) = Choose(row, decision, decisions?.Model);
            inspectRanking?.Add(new RankingInspection(row.Ranked.Select(t => t.Food).ToList(), row.RankingReason, outcome));
            nearby?.Add(row.Ranked.Take(TraceSize).Select(t => new NearbyFood(t.Food.DisplayName, t.Food.Per100)).ToList());
            result.Add(chosen);
        }
        var dishes = candidates.SelectMany(c => c.Ranked.Select(r => r.Food).Concat(c.Shortlist).Append(c.Usual))
            .Where(f => f?.Category == nameof(FoodCategory.Dishes)).Select(f => f!.Id).ToHashSet();
        await OfferStatesAsync(items, result, dishes, ct);
        if (repeat is not null) await UseLastAmountsAsync(items, result, ct);
        return result;
    }

    /// <summary>
    /// The item as the decider is asked about it: a word with a default goes in under the default's English name, as
    /// "олио" does under sunflower oil. Not when one of the account's own foods is an option, which the word may mean.
    /// </summary>
    private static ParsedFoodItem Asked(Candidates c) =>
        c.Shortlist.Count == 0 ? c.Item
        : c.UnspecifiedOil ? c.Item with { NameEn = ProductVariants.DefaultOilEn }
        : c.Default is { } food && !c.Shortlist.Any(f => f.Own) ? c.Item with { NameEn = food.Name }
        : c.Item;

    internal const string CookedNote = "Counted as weighed after cooking.";
    internal const string DryNote = "Counted as weighed before cooking.";

    /// <summary>
    /// A weighed staple whose state the text doesn't give (SPEC 6.1 step 4): 150 g of white rice is about 195 kcal cooked
    /// and 548 kcal dry. The row asks when it was weighed, with the same staple the other way ready to switch to. When
    /// the matched food is the other way from the parser's reading (cooked, for rice and pasta) and it isn't the account's
    /// own or usual food, the row starts on the food that fits the reading; "Ориз Басмати" at 357 kcal for "200 г басмати
    /// ориз" made a 714 kcal row.
    /// </summary>
    /// <param name="dishes">The foods among the matches that are dishes: a cooked one with a staple in it ("Спанак с ориз") was not weighed as dry rice.</param>
    private async Task OfferStatesAsync(List<ParsedFoodItem> items, List<ConfirmItem> result, HashSet<int> dishes, CancellationToken ct)
    {
        var found = new Dictionary<(string, FoodState, int?), FoodMatch?>();
        // A recipe named after a staple ("Ориз с пиле") is a dish, not rice that was weighed cooked or dry.
        var recipes = await foods.RecipeIdsAsync(result.Select(r => r.FoodItemId).OfType<int>(), ct);
        for (var n = 0; n < result.Count; n++)
        {
            var (item, row) = (items[n], result[n]);
            var typed = item.NameOriginal + " " + item.Preparation;
            var staple = FoodStates.Staple(item.NameEn) ?? FoodStates.Staple(item.NameOriginal);
            // Poultry cuts and plain ground meats are weighed raw or cooked as often as rice (QA 2026-11-24 M7,
            // feedback #14). Only a raw word settles it: "на скара" says how it was made, not when it was weighed.
            var meat = staple is null ? FoodStates.Meat(item.NameEn) ?? FoodStates.Meat(item.NameOriginal) : null;
            if (row.FoodItemId is not { } id || recipes.Contains(id) || (staple ?? meat) is not { } kind)
            {
                continue;
            }

            var settlesWeight = staple is not null
                ? FoodStates.Stated(typed) || FoodStates.SaysDry(item.NameEn)
                : FoodStates.StatesRaw(typed);
            var askChoice = item.GramsStated && !settlesWeight;
            var stated = settlesWeight || !item.GramsStated && FoodStates.FromName(typed) != FoodState.NotApplicable;
            if (!askChoice && !stated)
            {
                continue;
            }

            var desired = stated
                ? (staple is not null ? FoodStates.StatedState(typed, item.NameEn) : FoodStates.FromName(typed))
                : item.State;
            if (!askChoice && (row.Usual || row.Own || desired == FoodState.NotApplicable))
            {
                continue;
            }

            // The matched food has to be the staple too: a rice bar matched for "basmati rice" has no cooked version, nor
            // do deli slices of chicken breast or beef patties.
            var matchedName = row.MatchedNameEn ?? row.MatchedName;
            var current = staple is not null
                ? FoodStates.Staple(matchedName) == staple || FoodStates.Staple(row.MatchedName) == staple
                    ? FoodStates.OfStaple(matchedName, row.MatchedName, row.Per100.Kcal)
                    : FoodState.NotApplicable
                : FoodStates.Meat(matchedName) == meat || FoodStates.Meat(row.MatchedName) == meat
                    ? FoodStates.OfMeat(matchedName, row.MatchedName)
                    : FoodState.NotApplicable;
            if (current == FoodState.NotApplicable && meat is not null && !row.Usual && !row.Own && row.MatchModel is null)
            {
                // A plain cut typed ("chicken breast 200g grilled") but the ranking matched a product made from it (a deli
                // roll): the plain cut in the parser's reading, raw unless it said cooked, is what was meant (QA 2026-11-24
                // M7). A pick of the matching model's stands: it saw the products and chose.
                var reading = desired == FoodState.Cooked ? FoodState.Cooked : FoodState.Raw;
                var plainLean = FoodStates.IsGroundMeat(meat) ? FoodStates.LeanPercent(item.NameEn, item.NameOriginal) : null;
                if (!found.TryGetValue((kind, reading, plainLean), out var plain))
                {
                    found[(kind, reading, plainLean)] = plain = await MeatCounterpartAsync(kind, reading, plainLean, ct);
                }

                if (plain is not null)
                {
                    result[n] = row = Matched(item, plain, (row.Grams, row.AmountGuessed), Confidence.Medium, row.Notes.ToList(), row.MatchModel);
                    id = plain.Id;
                    current = reading;
                }
            }

            if (current == FoodState.NotApplicable || current == FoodState.Cooked && dishes.Contains(id))
            {
                continue;
            }

            var other = current == FoodState.Raw ? FoodState.Cooked : FoodState.Raw;
            if (!askChoice && desired != other)
            {
                continue;
            }

            var lean = meat is not null && FoodStates.IsGroundMeat(meat)
                ? FoodStates.LeanPercent(row.MatchedNameEn ?? row.MatchedName, row.MatchedName) ?? FoodStates.LeanPercent(item.NameEn, item.NameOriginal)
                : null;
            if (!found.TryGetValue((kind, other, lean), out var counterpart))
            {
                found[(kind, other, lean)] = counterpart = staple is not null
                    ? await CounterpartAsync(staple, other, ct)
                    : await MeatCounterpartAsync(kind, other, lean, ct);
            }

            if (counterpart is null)
            {
                continue;
            }

            var mine = new ChoiceFood(id, row.MatchedName ?? row.Description, row.Per100, current);
            if (desired == other && !row.Usual && !row.Own)
            {
                var notes = askChoice
                    ? row.Notes.Append(new LocalText(other == FoodState.Cooked ? CookedNote : DryNote)).ToList()
                    : row.Notes.ToList();
                result[n] = Matched(item, counterpart, (row.Grams, row.AmountGuessed), Confidence.Medium, notes, row.MatchModel) with
                {
                    Choice = askChoice ? new StateChoice(other, mine) : null,
                    State = other,
                };
            }
            else if (askChoice)
            {
                result[n] = row with
                {
                    Choice = new StateChoice(current, new ChoiceFood(counterpart.Id, counterpart.DisplayName, counterpart.Per100, other)),
                    State = current,
                };
            }
        }
    }

    private async Task<FoodMatch?> CachedCounterpartAsync(CounterpartCacheKey key, Func<Task<FoodMatch?>> find)
    {
        if (cache is null || foods.InTransaction)
        {
            return await find();
        }

        if (cache.TryGetValue(key, out FoodMatch? hit))
        {
            return hit;
        }

        var found = await find();
        cache.Set(key, found, CounterpartCacheTtl);
        return found;
    }

    /// <summary>The plain shared food for a staple in a state: "rice" cooked is a cooked white rice, not a niche variant.</summary>
    private Task<FoodMatch?> CounterpartAsync(string staple, FoodState state, CancellationToken ct) =>
        CachedCounterpartAsync(new CounterpartCacheKey(IsMeat: false, staple, state, null), async () =>
            (await foods.SearchAsync(staple, 120, MatchThreshold, ct))
                .Where(f => !f.Own && FoodStates.Staple(f.Name) == staple && NamesStaple(f, staple) && FoodStates.OfStaple(f.Name, f.NameBg, f.KcalPer100g) == state)
                .OrderByDescending(f => Rank(f, staple + (state == FoodState.Cooked ? " cooked" : " raw"), state))
                .FirstOrDefault());

    /// <summary>
    /// The food's main word is the staple: "Rice, white, ..." for rice. USDA files hot cereals under "Cereals, oats, ...",
    /// so there the next part counts, which is how oats find their cooked counterpart (QA 2026-11-24 L2).
    /// </summary>
    internal static bool NamesStaple(FoodMatch food, string staple)
    {
        var parts = food.Name.ToLowerInvariant().Split(',', StringSplitOptions.TrimEntries);
        bool Names(string part) => Words(part).Any(w => FoodStates.Staple(w) == staple);
        return Names(parts[0]) || parts[0] == "cereals" && parts.Length > 1 && Names(parts[1]);
    }

    /// <summary>
    /// The plain shared poultry cut or ground meat in a state: for poultry, the meat alone and roasted when cooked
    /// ("Chicken, broilers or fryers, breast, meat only, cooked, roasted", 165 kcal); for ground meat, the matching
    /// lean percentage as pan-browned crumbles when cooked (or unspecified/80% when none was named), never patties,
    /// loaves or branded products.
    /// </summary>
    private Task<FoodMatch?> MeatCounterpartAsync(string cut, FoodState state, int? leanPercent, CancellationToken ct) =>
        CachedCounterpartAsync(new CounterpartCacheKey(IsMeat: true, cut, state, leanPercent), async () =>
        {
            var ground = FoodStates.IsGroundMeat(cut);
            var secondQuery = ground
                ? cut["ground ".Length..] + ", ground"
                  + (leanPercent switch { 100 => ", fat free", { } p => $", {p}% lean", _ => "" })
                  + (state == FoodState.Cooked ? ", cooked, crumbles" : ", raw")
                : cut + ", meat only, " + (state == FoodState.Cooked ? "cooked, roasted" : "raw");

            // "chicken thigh" alone fills the 120 results with other chicken before the plain roasted thigh, and ground beef
            // has dozens of fat/preparation rows, so the plain cut's own words are searched too.
            return (await foods.SearchAsync(cut, 120, MatchThreshold, ct))
                .Concat(await foods.SearchAsync(secondQuery, 120, MatchThreshold, ct))
                .DistinctBy(f => f.Id)
                .Where(f => !f.Own && FoodStates.Meat(f.Name) == cut && FoodStates.OfMeat(f.Name, f.NameBg) == state)
                .OrderByDescending(f => PlainCut(f, state, ground, leanPercent))
                .ThenByDescending(f => Rank(f, cut + (state == FoodState.Cooked ? " cooked" : " raw"), state))
                .FirstOrDefault();
        });

    internal static int PlainCut(FoodMatch f, FoodState state, bool ground = false, int? leanPercent = null)
    {
        var name = (f.Name + " | " + f.NameBg).ToLowerInvariant();
        var score = 0;
        if (ground)
        {
            var candidateLean = FoodStates.LeanPercent(f.Name, f.NameBg);
            score += leanPercent is { } target
                ? candidateLean == target ? 100 : candidateLean is { } other ? -Math.Abs(target - other) : -10
                : candidateLean is null ? 2 : candidateLean == 80 ? 1 : 0;
            if (state == FoodState.Cooked && (name.Contains("crumbles") || name.Contains("pan-browned"))) score += 1;
            if (name.Contains("grass-fed") || name.Contains("australian") || name.Contains("new zealand")
                || name.Contains("with additives") || name.Contains("frozen")) score -= 2;
        }
        else
        {
            if (name.Contains("meat only") || name.Contains("skinless") || name.Contains("без кожа")) score += 2;
            if (name.Contains("meat and skin") || name.Contains("с кожа") || name.Contains("pre-basted") || name.Contains("added solution")
                || name.Contains("marinated") || name.Contains("маринов") || name.Contains("seasoned")) score -= 3;
            if (state == FoodState.Cooked && (name.Contains("roasted") || name.Contains("grilled"))) score += 1;
            if (name.Contains("fried") || name.Contains("пърж")) score -= 1;
        }

        // A product's name is its Bulgarian name: its own recipe, not the reference cut.
        if (string.Equals(f.Name, f.NameBg, StringComparison.OrdinalIgnoreCase)) score -= 2;
        return score;
    }

    /// <summary>The everyday rows an item's names are words of, as written, without cutting words, without "home-made" and without both.</summary>
    private static IEnumerable<EverydayFood> MentionedEveryday(ParsedFoodItem item) =>
        new[] { item, StripPreparation(AsWritten(item)), AsWritten(item) }.OfType<ParsedFoodItem>().SelectMany(i => new[] { i, Plain(i) }).OfType<ParsedFoodItem>().SelectMany(EverydayFoods.Mentioned);

    /// <summary>
    /// The ranking with the account's own food of exactly the item's name in front, whatever else is called that: it is
    /// what the words mean. It is looked up by itself, since the Bulgarian ranking reads only Bulgarian names and a food
    /// or recipe the account called "Тиквеник" has its name in the other column.
    /// </summary>
    /// <param name="named">The item whose names decide: the item itself, or without its cutting words or "home-made".</param>
    private async Task<Candidates> WithOwnAsync(Candidates local, ParsedFoodItem named, int take, CancellationToken ct)
    {
        var own = await OwnFoodNamedAsync(named, named.NameOriginal, ct)
            ?? (BulgarianLatin.ToCyrillic(named.NameOriginal) is { } reading ? await OwnFoodNamedAsync(named, reading, ct) : null);
        return own is null ? local : WithDefault(local, own, take);
    }

    /// <summary>This food leads the ranking, with at least the score that stands after an unsure pick: its name says what is meant, however the others compare.</summary>
    private static Candidates WithDefault(Candidates local, FoodMatch food, int take) => local with
    {
        Default = food,
        Ranked = local.Ranked.Where(r => r.Food.Id != food.Id).Prepend((food, Math.Max(UnsurePickFallbackFloor, local.Best?.Score ?? 0))).Take(take).ToList(),
    };

    /// <summary>
    /// The ranking with the item's everyday meaning applied: its default food leads, or it is marked as vague. The
    /// account's own food keeps its place when it is the ranking's supported match or has exactly the item's name
    /// (<see cref="WithOwnAsync"/>), the English one included.
    /// </summary>
    /// <param name="named">The item whose names decide: the item itself, or without its cutting words or "home-made".</param>
    private async Task<Candidates> WithEverydayAsync(Candidates local, ParsedFoodItem named, int take,
        bool askModel, IReadOnlyDictionary<SharedFoodName, FoodMatch> everyday, CancellationToken ct)
    {
        if (local.Default is not null || EverydayFoods.For(named) is not { } row || local.Supported && local.Best is { Food.Own: true })
        {
            return local;
        }

        var reading = BulgarianLatin.ToCyrillic(named.NameOriginal);
        var food = await OwnFoodNamedAsync(named, named.NameEn, ct);
        if (food is null && row.Vague)
        {
            // "Супа" may be the account's "Моята супа". Which one, or none, is for the decider; without it, an estimate.
            var own = new List<FoodMatch>();
            foreach (var name in askModel ? new[] { named.NameOriginal, reading, named.NameEn }.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase) : [])
            {
                own.AddRange((await SearchNamedAsync(name, ct)).Where(f => f.Own && (EverydayFoods.IsKindOf(row, f.Name) || EverydayFoods.IsKindOf(row, f.NameBg))));
            }

            return local with { Vague = true, Shortlist = own.DistinctBy(f => f.Id).Take(ShortlistBest).ToList() };
        }

        food ??= row.Pick(EverydayFoods.State(named), everyday);
        // A cup of "какао" or "oatmeal" is the prepared one, and one of "протеин", which has none, isn't anything known. A
        // cup of icing sugar is still icing sugar. A home-made one was already tried by its own name.
        if (food is not null && IsPowderFor(named, food, reading))
        {
            if (local.Stripped is not null) return local;
            var prepared = (row.Cooked is null ? EverydayFoods.Siblings(row) : [row])
                .Select(r => r.Pick(FoodState.Cooked, everyday)).FirstOrDefault(f => f is not null);
            if (prepared is null && food.Category == nameof(FoodCategory.Drinks)) return local with { RuledOut = true };
            food = prepared ?? food;
        }

        return food is null ? local : WithDefault(local, food, take);
    }

    /// <summary>
    /// The as-written match is another food than the everyday word left without its cutting words, a kind nobody typed, or a
    /// maker's product nobody named: "diced onion" is an onion, not a shop's bag of frozen diced onion, which has both words.
    /// </summary>
    private static bool SharesOnlyTheCut(Candidates local, ParsedFoodItem stripped) =>
        local is { Default: null, Best: { Food: { Own: false } food } } && EverydayFoods.For(stripped) is not null
        && (!HeadMatches(food, stripped.NameEn) && !HeadMatches(food, stripped.NameOriginal, bulgarian: true)
            || FoodItemService.IsProduct(food) && !ProductVariants.NamedBrand(food.Brand, Typed(local.Item))
            || AddsAKind(food, local.Item, stripped));

    /// <summary>The first two fields of the food's name have a word that is neither typed nor in the everyday word's own foods: "Cheese, parmesan, grated" for "настъргано сирене". Frozen isn't a kind.</summary>
    private static bool AddsAKind(FoodMatch food, ParsedFoodItem item, ParsedFoodItem stripped)
    {
        var known = IdentityWords(Typed(item));
        if (EverydayFoods.For(stripped) is { } row) known.UnionWith(row.English.Concat(row.Foods.Select(f => f.Name)).SelectMany(name => IdentityWords(name)));
        var kind = Words(string.Join(' ', food.Name.Split(',').Take(2))).Where(w => w != "frozen" && !IsCutWord(w));
        return food.Source == nameof(FoodSource.Usda) && !IdentityWords(string.Join(' ', kind)).IsSubsetOf(known);
    }

    private async Task<Candidates> RankCandidatesAsync(ParsedFoodItem item, FoodMatch? usual, int rankDepth, bool askModel,
        IReadOnlyDictionary<SharedFoodName, FoodMatch> everyday, CancellationToken ct)
    {
        // "Domashen bob" is matched as "домашен боб", unless the account has a food it calls that in Latin letters. The row
        // keeps what the user typed, and the decider's options are searched by both.
        if (usual is null && AsWritten(item) is var written && written != item && await OwnFoodNamedAsync(item, item.NameOriginal, ct) is null)
        {
            var read = await RankCandidatesAsync(written, usual, rankDepth, askModel, everyday, ct);
            return read with { Item = item, Reading = written.NameOriginal, Stripped = read.Stripped ?? written };
        }

        var rank = usual is null || rankDepth >= TraceSize;
        if (askModel) rankDepth = Math.Max(rankDepth, ShortlistBest);
        var scored = rank ? await ScoreAsync(item, ct) : [];
        FoodMatch? source = null;
        var local = new Candidates(item, usual, rank ? Top(scored, item, rankDepth, out source) : [], [], ExcludedSource: source);
        if (usual is null)
        {
            local = await WithOwnAsync(local, item, rankDepth, ct);
            local = await WithEverydayAsync(local, item, rankDepth, askModel, everyday, ct);
            // "Домашно чили" is vague, but not for an account with a "Чили" or "Chili" of its own.
            if (local.Vague && Plain(item) is { } bareName)
            {
                var mine = await WithOwnAsync(local, bareName, rankDepth, ct);
                if (mine.Default is null && await OwnFoodNamedAsync(bareName, bareName.NameEn, ct) is { } own) mine = WithDefault(local, own, rankDepth);
                if (mine.Default is not null) return mine with { Vague = false, Shortlist = [] };
            }

            if (local.Vague) return local;
        }

        var uncut = StripPreparation(item);
        // "Нарязана домашна луканка" is the account's or the catalogue's "Домашна луканка" before it is any sliced one.
        if (rank && usual is null && uncut is not null && Plain(uncut) is { } neither && local.Default is null)
        {
            local = await WithOwnAsync(local, uncut, rankDepth, ct);
            if (local.Default is null && await WithoutCuttingAsync(local, uncut) is { Supported: true, Best: { } whole } homeMade && IsHomeMade(whole.Food) && IsItself(homeMade, neither))
            {
                return homeMade;
            }
        }

        // "Домашен тиквеник": no food is home-made or natural by name, so the plain one is what was meant. Only then, since
        // "Натурален скир" and "Домашно кисело мляко" are foods of their own beside a plain "Скир" and the everyday yogurt.
        if (rank && usual is null && Plain(item) is { } plain && !IsItself(local, plain))
        {
            var retried = new Candidates(item, usual, Top(await ScoreAsync(plain, ct), plain, rankDepth, out var plainSource), [], Stripped: plain, ExcludedSource: plainSource);
            retried = await WithOwnAsync(retried, plain, rankDepth, ct);
            retried = await WithEverydayAsync(retried, plain, rankDepth, askModel, everyday, ct);
            if (retried.Vague) return retried;
            if ((retried.Default is not null || !local.Supported) && CanStandIn(retried, plain, everyday)) local = retried;
            else if (local.Supported) local = local with { RuledOut = true };
        }

        // When the words as written give no supported match, retry without clearly mechanical cutting words
        // ("grated kashkaval", "настърган кашкавал", "diced onion") before trying Cyrillic transliteration. A food of the
        // account's of exactly the typed name is a match, so their "Нарязан кашкавал" doesn't give way to the shared
        // "Кашкавал". "Нарязан домашен хляб" has both kinds of words, so it is also tried without either.
        if (rank && usual is null && uncut is not null)
        {
            local = await WithoutCuttingAsync(local, uncut);
            if (!local.Vague && Plain(uncut) is { } bare && !IsItself(local, bare)) local = await WithoutCuttingAsync(local, bare);
            if (local.Vague) return local;
        }

        // Bulgarian typed in Latin letters ("boza") meets no Cyrillic-only product name. When nothing else holds up,
        // its Cyrillic reading is searched as Bulgarian too (QA 2026-11-24 M4). Only then: an English name read in
        // Cyrillic is noise, and a supported match needs no help. One that was ruled out had its words read already.
        if (rank && usual is null && !local.Supported && !local.RuledOut && BulgarianLatin.ToCyrillic(item.NameOriginal) is { } reading
            && !(ProductVariants.IsUnspecifiedOil(reading) && !ProductVariants.IsUnspecifiedOil(item, reading)))
        {
            scored.AddRange(ProductVariants.IsUnspecifiedOil(item, reading)
                ? await ScoreUnspecifiedOilAsync(item, Typed(item, reading) + " " + item.Preparation, ct)
                : await ScoreLanguageAsync(reading, bulgarian: true, item.State, Typed(item, reading) + " " + item.Preparation, ct));
            local = new Candidates(item, usual, Top(scored, item, rankDepth, out var cyrillicSource, reading), [], reading, ExcludedSource: cyrillicSource);
        }

        return local;

        // An everyday word also gets the retry when the match is another food that only shares the cutting word ("sliced
        // sausage" met a liver sausage sold sliced), but then only its default counts. So does what is left of "настъргано
        // домашно сирене", which without "домашно" alone met a grated parmesan.
        async Task<Candidates> WithoutCuttingAsync(Candidates written, ParsedFoodItem stripped)
        {
            var guessed = written is { Stripped: not null, Default: null } && EverydayFoods.For(stripped) is not null;
            if (written.Supported && !guessed && !SharesOnlyTheCut(written, stripped)) return written;
            var fallback = Top(await ScoreAsync(stripped, ct), stripped, rankDepth, out var strippedSource);
            var retried = new Candidates(item, usual, fallback, [], Stripped: stripped, ExcludedSource: strippedSource);
            // Not for poultry cuts and ground meat: "sliced chicken breast" is as often a deli meat as the plain cut.
            if (FoodStates.Meat(stripped.NameEn) is null && FoodStates.Meat(stripped.NameOriginal) is null)
            {
                retried = await WithOwnAsync(retried, stripped, rankDepth, ct);
                retried = await WithEverydayAsync(retried, stripped, rankDepth, askModel, everyday, ct);
            }

            var accepted = retried.Default is not null || !written.Supported && CleanFallback(stripped, fallback);
            return retried.Vague || accepted && (stripped == uncut || CanStandIn(retried, stripped, everyday)) ? retried : written;
        }
    }

    /// <summary>
    /// The item without "home-made" and the like, which fill the results with other home-made foods: "домашна лазаня" met a
    /// лютеница and a бешамел before any lasagna. Null when neither name has such a word.
    /// </summary>
    private static ParsedFoodItem? Plain(ParsedFoodItem item)
    {
        var (english, original) = (EverydayFoods.Plain(item.NameEn), EverydayFoods.Plain(item.NameOriginal));
        return english == item.NameEn && original == item.NameOriginal ? null : item with { NameEn = english, NameOriginal = original };
    }

    /// <summary>
    /// The item with its original name in Cyrillic, when that is Bulgarian typed in Latin letters beyond doubt: its reading
    /// has "домашен" or "натурален" in it. The parser's English for it ("homemade yogurt") finds some plain food, which
    /// would otherwise keep the reading from being searched.
    /// </summary>
    private static ParsedFoodItem AsWritten(ParsedFoodItem item) =>
        BulgarianLatin.ToCyrillic(item.NameOriginal) is { } reading && EverydayFoods.Plain(reading) != reading ? item with { NameOriginal = reading } : item;

    /// <summary>
    /// The match as written is the home-made or natural food the item names. Beside an everyday word it has to be that
    /// word and nothing more than how it was cooked and what is in it: "Печен боб, домашен" is "домашен боб" and "Домашна
    /// паста с яйца, варена" is "домашна паста", but "Домашна паста без яйца" has both words of "домашни яйца" and is not eggs.
    /// </summary>
    private static bool IsItself(Candidates local, ParsedFoodItem plain) =>
        local.Default is not null || local.Supported && local.Best is { Food: var food }
            && (food.Own || EverydayFoods.For(plain) is not { } row
                || new[] { food.Name, food.NameBg }.OfType<string>().Any(name => IsWord(name, row) || IsHomeMade(food) && IsWord(Company().Split(name)[0], row)));

    private static bool IsWord(string name, EverydayFood row) => EverydayFoods.Find(Uncooked(EverydayFoods.Plain(name))) == row;

    /// <summary>
    /// A home-made or natural item may be counted as what its name without that word found: an everyday word's food, the
    /// account's own, one that is home-made by name, or a plain food that is named after it. A shop's product, a restaurant's
    /// dish, a diet version or another niche entry that nobody named is worse than an estimate: home-made pizza is no
    /// "School Lunch, pizza, ...", and a home-made hot dog no "Pickle relish, hot dog".
    /// </summary>
    /// <param name="plain">The item without "home-made", and without its cutting words when those were left out too.</param>
    private static bool CanStandIn(Candidates retried, ParsedFoodItem plain, IReadOnlyDictionary<SharedFoodName, FoodMatch> everyday)
    {
        if (retried is not { Supported: true, Best: { Food: var food } } || !food.Own && IsDryFor(plain, food, everyday)) return false;
        if (retried.Default is not null || food.Own || IsHomeMade(food)) return true;
        var typed = Typed(retried.Item);
        return (FoodItemService.IsProduct(food) ? ProductVariants.Names(food, typed)
                : food.Source != nameof(FoodSource.Usda) || !NamesOtherBrand(food, typed)
                    && !Niche.Concat(Lightened).Any(n => food.Name.Contains(n, StringComparison.OrdinalIgnoreCase) && !typed.Contains(n.Trim(), StringComparison.OrdinalIgnoreCase)))
            && (HeadMatches(food, plain.NameEn) || HeadMatches(food, plain.NameOriginal, bulgarian: true))
            && CleanFallback(plain, retried.Ranked);
    }

    /// <summary>
    /// What is made at home is ready to eat, so unless the item is raw it isn't a dry staple ("домашна паста" is not a pack
    /// of pasta), nor an everyday word's food that has less than half the energy once cooked: semolina and polenta. A drink or
    /// a soup is mostly water, so a food with over 30 g of protein, carbs and fat in 100 g is its powder, its concentrate or
    /// a cake.
    /// </summary>
    private static bool IsDryFor(ParsedFoodItem item, FoodMatch food, IReadOnlyDictionary<SharedFoodName, FoodMatch> everyday)
    {
        if (ExpectsPrepared(item) && food.Category != nameof(FoodCategory.FatsAndOils) && Solids(food) > 30) return true;
        if (item.State == FoodState.Raw) return false;
        return EverydayFoods.For(item)?.Pick(FoodState.Cooked, everyday) is { } cooked && cooked.KcalPer100g * 2 < food.KcalPer100g
            || (FoodStates.Staple(food.Name) ?? FoodStates.Staple(food.NameBg)) is not null && FoodStates.OfStaple(food.Name, food.NameBg, food.KcalPer100g) == FoodState.Raw;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\s+(?:with|without|с|със|без)\s+", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex Company();

    /// <summary>The food is home-made or natural by name.</summary>
    private static bool IsHomeMade(FoodMatch food) => new[] { food.Name, food.NameBg }.OfType<string>().Any(name => EverydayFoods.Plain(name) != name);

    private static string Uncooked(string name) => string.Join(' ', name.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries).Where(w => !FoodStates.Stated(w)));

    /// <summary>The account's own food of exactly this name. The same search as the ranking's, so within a parse it is usually answered from its cache.</summary>
    /// <param name="item">What was eaten: the account's raw "Пилешко филе" or dry "Ориз" isn't that when it was grilled or boiled.</param>
    private async Task<FoodMatch?> OwnFoodNamedAsync(ParsedFoodItem item, string typed, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(item.Preparation) && !IsOnlyCutting(item.Preparation) && !typed.Contains(item.Preparation.Trim(), StringComparison.OrdinalIgnoreCase)
            && !(FoodStates.Stated(typed) && FoodStates.StatedState(typed) == FoodStates.StatedState(item.Preparation)))
        {
            return null;
        }

        bool Same(string? name) => string.Equals(name?.Trim(), typed.Trim(), StringComparison.OrdinalIgnoreCase);
        return (await SearchNamedAsync(typed, ct)).FirstOrDefault(f => f.Own && (Same(f.Name) || Same(f.NameBg)) && !RepeatLoggingService.Contradicts(item, f));
    }

    private Task<List<FoodMatch>> SearchNamedAsync(string typed, CancellationToken ct) => foods.SearchAsync(typed, 120, MatchThreshold, ct, includeBrand: true);

    /// <summary>
    /// The decider's options: the default first, then the closest names, and in the last places the ranking's best foods
    /// and an everyday food of either name that are not among them. By similarity alone "sugar" ties with 96 foods and
    /// plain sugar came about 100th, so the decider never saw it.
    /// </summary>
    private async Task<Candidates> WithShortlistAsync(Candidates local, IReadOnlyDictionary<SharedFoodName, FoodMatch> everyday, CancellationToken ct)
    {
        var typed = Typed(local.Item, local.Reading);
        var named = local.Stripped ?? local.Item;
        var reading = BulgarianLatin.ToCyrillic(named.NameOriginal);
        var closest = Shortlist((await ClosestAsync(local, ct))
            .Where(f => !IsOnlyItsSource(f, named, typed, reading) && !ExcludedAsStandIn(f, local.ExcludedSource, named, typed, reading)), typed);
        var wanted = local.Ranked.Take(ShortlistBest).Select(r => r.Food)
            .Concat(MentionedEveryday(local.Item).Select(r => r.Pick(EverydayFoods.State(local.Item), everyday)).OfType<FoodMatch>()
                .Where(f => !IsOnlyItsSource(f, named, typed, reading)));
        return local with { Shortlist = Complete(closest, local.Default, wanted, typed) };
    }

    internal static List<FoodMatch> Complete(IReadOnlyList<FoodMatch> closest, FoodMatch? first, IEnumerable<FoodMatch> wanted, string typed)
    {
        var options = first is null ? [.. closest] : closest.Where(f => !SameOption(f, first)).Prepend(first).ToList();
        var missing = new List<FoodMatch>();
        foreach (var food in wanted)
        {
            if (!options.Concat(missing).Any(o => SameOption(o, food))) missing.Add(food);
        }

        // A food that would fall off the end is itself wanted when the ranking has it, or the same product of another maker.
        var kept = options.Where(o => wanted.Any(w => SameOption(o, w))).Select(o => o.Id).ToHashSet();
        for (var i = options.Count - 1; i > 0 && options.Count + missing.Count > ShortlistSize; i--)
        {
            if (!kept.Contains(options[i].Id)) options.RemoveAt(i);
        }

        return [.. options, .. missing];

        // The same food, or the same-named product Collapse would have merged with it.
        bool SameOption(FoodMatch a, FoodMatch b) => a.Id == b.Id || Collapse([a, b], f => f, (_, f) => f, typed).Count == 1;
    }

    /// <summary>The closest names in the database to the item's, unordered and with repeats (<see cref="Shortlist"/>).</summary>
    private async Task<List<FoodMatch>> ClosestAsync(Candidates local, CancellationToken ct)
    {
        var item = local.Item;
        if (local.UnspecifiedOil)
        {
            var oil = await foods.SearchAsync(ProductVariants.DefaultOilEn, ShortlistSize, ShortlistThreshold, ct);
            if (HasCyrillic(item.NameOriginal) || local.Reading is not null)
                oil.AddRange(await foods.SearchAsync(ProductVariants.DefaultOilBg, ShortlistSize, ShortlistThreshold, ct));
            return oil;
        }

        if (local.SpecificOil is { } specific)
        {
            var specificFound = await foods.SearchAsync(specific, ShortlistSize, ShortlistThreshold, ct);
            if (ProductVariants.BulgarianOilAlternate(specific) is { } alt)
                specificFound.AddRange(await foods.SearchAsync(alt, ShortlistSize, ShortlistThreshold, ct));
            if (local.Stripped is not null && ProductVariants.SpecificOilName(item) is { } written && written != specific)
                specificFound.AddRange(await foods.SearchAsync(written, ShortlistSize, ShortlistThreshold, ct));
            if (local.Reading is { } sr)
                specificFound.AddRange(await foods.SearchAsync(sr, ShortlistSize, ShortlistThreshold, ct));
            return specificFound;
        }

        var found = await foods.SearchAsync(item.NameEn, ShortlistSize, ShortlistThreshold, ct);
        if (!string.Equals(item.NameOriginal, item.NameEn, StringComparison.OrdinalIgnoreCase))
            found.AddRange(await foods.SearchAsync(item.NameOriginal, ShortlistSize, ShortlistThreshold, ct));
        // The shorter names of an item nothing matched, too. When a home-made food matched, the plain name is no help: it
        // would fill the options with plain ones.
        var uncut = local.Supported ? null : StripPreparation(local.Stripped ?? item);
        foreach (var s in new[] { local.Stripped, uncut, local.Supported ? null : Plain(uncut ?? local.Stripped ?? item) }.OfType<ParsedFoodItem>())
        {
            if (!string.Equals(s.NameEn, item.NameEn, StringComparison.OrdinalIgnoreCase))
                found.AddRange(await foods.SearchAsync(s.NameEn, ShortlistSize, ShortlistThreshold, ct));
            if (!string.Equals(s.NameOriginal, item.NameOriginal, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(s.NameOriginal, s.NameEn, StringComparison.OrdinalIgnoreCase))
                found.AddRange(await foods.SearchAsync(s.NameOriginal, ShortlistSize, ShortlistThreshold, ct));
        }

        if (local.Reading is { } r)
            found.AddRange(await foods.SearchAsync(r, ShortlistSize, ShortlistThreshold, ct));
        if (ProductVariants.WithLatinBrands(item.NameOriginal) is { } latin)
            found.AddRange(await foods.SearchAsync(latin, ShortlistSize, ShortlistThreshold, ct, includeBrand: true));
        return found;
    }

    private static bool HasCyrillic(string text) => text.Any(c => c is >= 'а' and <= 'я' or >= 'А' and <= 'Я');

    // Clearly mechanical cutting words that do not change per-100 g nutrition, used only as a fallback when the
    // words as written have no supported match. Excludes words that name a product or change the food.
    private static readonly HashSet<string> CutWordsEn =
        ["grated", "shredded", "sliced", "chopped", "diced", "cubed", "julienned", "halved", "quartered",
         "crumbled", "pitted", "deseeded", "cored"];

    private static readonly string[] CutStemsBg =
        ["настърган", "рендосан", "нарязан", "рязан", "накълцан", "наситнен", "натрошен", "разполовен"];

    private static readonly HashSet<string> PrepAdverbs =
        ["finely", "coarsely", "roughly", "thinly", "thickly", "freshly",
         "ситно", "едро", "тънко", "дебело", "прясно"];

    private static readonly string[] BgAdjectiveEndings = ["", "а", "о", "и", "ият", "ия", "ата", "ото", "ите"];

    private static bool IsCutWord(string word)
    {
        var lower = word.ToLowerInvariant();
        if (lower.IndexOfAny(['-', '/']) < 0) return IsSingleCutWord(lower);
        var parts = lower.Split(['-', '/'], StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 0 && parts.Any(IsSingleCutWord) && parts.All(p => IsSingleCutWord(p) || PrepAdverbs.Contains(p));
    }

    private static bool IsSingleCutWord(string lower) =>
        CutWordsEn.Contains(lower)
        || CutStemsBg.Any(stem => lower.StartsWith(stem, StringComparison.Ordinal) && BgAdjectiveEndings.Contains(lower[stem.Length..]));

    /// <summary>Every word is a cutting word or says how it was cut: "нарязан", "finely chopped".</summary>
    internal static bool IsOnlyCutting(string text)
    {
        var words = text.ToLowerInvariant().Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries);
        return words.Any(IsCutWord) && words.All(w => IsCutWord(w) || PrepAdverbs.Contains(w));
    }

    private static ParsedFoodItem? StripPreparation(ParsedFoodItem item)
    {
        var en = StripPreparation(item.NameEn);
        var orig = StripPreparation(item.NameOriginal);
        return en == item.NameEn && orig == item.NameOriginal ? null : item with { NameEn = en, NameOriginal = orig };
    }

    /// <summary>
    /// Removes clearly mechanical cutting words (grated, sliced, настърган, …) and any manner adverb immediately
    /// preceding one ("finely chopped", "ситно нарязан"), leaving adverbs that describe the food itself ("нарязано
    /// прясно зеле" keeps "прясно"). Returns the original text when nothing is removed or nothing would remain.
    /// </summary>
    internal static string StripPreparation(string text)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var cut = words.Select(w => IsCutWord(w.Trim(',', ';', '(', ')'))).ToArray();
        if (!cut.Contains(true)) return text;
        var kept = new List<string>(words.Length);
        for (var i = 0; i < words.Length; i++)
        {
            if (cut[i]) continue;
            if (i + 1 < words.Length && cut[i + 1] && PrepAdverbs.Contains(words[i].Trim(',', ';', '(', ')').ToLowerInvariant())) continue;
            kept.Add(words[i]);
        }

        return kept.Count == 0 ? text : string.Join(' ', kept).TrimEnd(',', ';').Trim();
    }

    /// <summary>
    /// The cut-stripped fallback accepts a candidate only when it passes <see cref="Identity"/>, matches a plain meat
    /// cut if the stripped query names one (not a deli roll or breaded product), and has no unrequested variety word
    /// in the matching name's head ("Пуешка наденица" for "наденица", "Пшеничен глутен (сейтан на прах)" for "сейтан"),
    /// is not just what the food comes in or with, and names it in its first two fields.
    /// </summary>
    private static bool CleanFallback(ParsedFoodItem stripped, IReadOnlyList<(FoodMatch Food, double Score)> ranked)
    {
        if (Identity(stripped, ranked) is not (IdentityEvidence.Complete or IdentityEvidence.PartialWithLead)) return false;
        var food = ranked[0].Food;
        var meat = FoodStates.Meat(stripped.NameEn) ?? FoodStates.Meat(stripped.NameOriginal);
        if (meat is not null && FoodStates.Meat(food.Name) != meat && FoodStates.Meat(food.NameBg) != meat) return false;
        foreach (var (query, name, bulgarian) in Renderings(stripped, food, null))
        {
            var wanted = IdentityWords(FoodWords(query));
            if (wanted.Count == 0) continue;
            var available = IdentityWords(name, allForms: true);
            if (food.Brand is { } brand && wanted.Overlaps(available.Except(IdentityWords(brand)))) available.UnionWith(IdentityWords(brand));
            if (!wanted.IsSubsetOf(available)) continue;
            var head = Head(name.ToLowerInvariant());
            // How many of the head's words the text has.
            int Met(string text)
            {
                var words = (bulgarian ? Words(text).Select(Stem) : Words(text)).ToHashSet();
                return head.Count(w => bulgarian ? Forms(w).Any(words.Contains) : words.Contains(w));
            }

            var met = Met(query);
            // "olives in oil" are olives: what they come in or with is not the food ("Oil, olive, salad or cooking").
            if (met > 0 && Met(System.Text.RegularExpressions.Regex.Split(query.ToLowerInvariant(), @"\s+(?:in|with|в|във|с|със)\s+")[0]) == 0) continue;
            // A name that starts with another word has to name the food in its first two fields ("Cheese, kashkaval, ..."):
            // further on it is a detail ("Oil, industrial, soy, ... for popcorn and flavoring vegetables").
            if (met == 0 && !wanted.IsSubsetOf(IdentityWords(string.Join(' ', name.Split(',').Take(2)), allForms: true))) continue;
            if (met == 0 || met == head.Count) return true;
        }

        return false;
    }

    /// <returns>The row, and which path chose it (reported by the benchmark).</returns>
    private static (ConfirmItem Row, string Outcome) Choose(Candidates candidates, MatchDecision? decision, string? model)
    {
        var item = candidates.Item;
        var notes = new List<LocalText>();
        if (!string.IsNullOrEmpty(item.Assumption))
        {
            notes.Add(new LocalText(item.Assumption));
        }

        if (candidates.Usual is { } mine)
        {
            return (Matched(item, mine, Portion(item, mine, notes), Confidence.High, notes, null) with { Usual = true }, "usual food");
        }

        if (candidates.Vague && !(decision is { FoodItemId: { } dish, Confidence: >= PickFloor } && candidates.Shortlist.Any(f => f.Id == dish)))
        {
            return (Estimate(item, notes, null), "estimate: vague word");
        }

        if (decision is { FoodItemId: not null } && decision.Confidence < PickFloor && candidates.Best is not { Score: >= UnsurePickFallbackFloor })
        {
            return (Estimate(item, notes, model), "estimate: unsure decider pick, weak ranking");
        }
        if (decision is { FoodItemId: { } id } && decision.Confidence >= PickFloor && candidates.Shortlist.FirstOrDefault(c => c.Id == id) is { } pick)
        {
            var confidence = decision.Confidence >= HighPickConfidence ? Confidence.High : Confidence.Medium;
            return (Matched(item, pick, Portion(item, pick, notes), confidence, notes, model), "decider pick");
        }
        if (decision is { FoodItemId: null } && (decision.Confidence >= NoneGate || candidates.Best is not { Score: >= NoneFallbackFloor }))
        {
            return (Estimate(item, notes, model), decision.Confidence >= NoneGate ? "estimate: decider none" : "estimate: unsure decider none, weak ranking");
        }
        var path = decision switch
        {
            null when candidates.Shortlist.Count > 0 => "ranking: no decider answer",
            null => "ranking",
            { FoodItemId: null } => "ranking: after unsure decider none",
            { Confidence: < PickFloor } => "ranking: after unsure decider pick",
            _ => "ranking: decider pick not offered",
        };
        if (candidates.Supported && candidates.Best is { } best)
        {
            // "Database" (High) only for a close match whose main food word is one the user wrote; otherwise the
            // confirmation marks it "Check this" (QA: a banana matched a strawberry-banana mousse as Database).
            var (headQuery, headBg) = candidates.SpecificOil is { } specific
                ? (specific, HasCyrillic(specific) && best.Food.NameBg is not null)
                : best.Food.NameBg is null || string.Equals(item.NameOriginal, item.NameEn, StringComparison.OrdinalIgnoreCase)
                    ? (item.NameEn, false)
                    : (item.NameOriginal, true);
            // A plain food found for a home-made one may be another thing altogether: raw peppers for "домашно чили".
            var plainInstead = candidates.Stripped is not null && Plain(AsWritten(item)) is not null && !IsHomeMade(best.Food);
            var confidence = candidates.Default is not null || best.Score >= HighConfidence && !plainInstead
                && (HeadMatches(best.Food, headQuery, headBg)
                    || (!best.Food.Own && candidates.UnspecifiedOil && HeadMatches(best.Food, ProductVariants.DefaultOilEn))
                    || (candidates.SpecificOil is { } s && ProductVariants.BulgarianOilAlternate(s) is { } alt && HeadMatches(best.Food, alt, headBg)))
                ? Confidence.High : Confidence.Medium;
            return (Matched(item, best.Food, Portion(item, best.Food, notes), confidence, notes, null), path);
        }
        return (Estimate(item, notes, null), candidates.Best is null ? "estimate: no candidates" : "estimate: " + path + ", identity not supported");
    }


    internal enum IdentityEvidence { Empty, Insufficient, Complete, PartialWithLead }

    // Preparation and generic descriptors can corroborate a match in Rank, but cannot identify a food.
    private static readonly HashSet<string> Descriptors =
        ["a", "an", "the", "of", "and", "with", "from", "in", "for", "without", "с", "със", "за", "на", "от", "и", "без",
         "plain", "fresh", "large", "small", "голям", "голяма", "голямо", "малък", "пресен", "прясна", "dry", "dried"];

    /// <param name="reading">The Cyrillic reading of a name typed in Latin letters, compared with the Bulgarian name.</param>
    internal static IdentityEvidence Identity(ParsedFoodItem item, IReadOnlyList<(FoodMatch Food, double Score)> ranked, string? reading = null)
    {
        if (ranked.Count == 0) return IdentityEvidence.Empty;
        var (food, score) = ranked[0];
        var partial = false;
        foreach (var (query, name, _) in Renderings(item, food, reading))
        {
            if (OtherDishOfAMaker(food, name, query)) continue;
            // Use the same food identity wording as candidate retrieval.
            var wanted = IdentityWords(FoodWords(query));
            if (wanted.Count == 0) continue;
            var available = IdentityWords(name, allForms: true);
            // Brand can complete the requested name only when the product itself supplied evidence.
            if (food.Brand is { } brand && wanted.Overlaps(available.Except(IdentityWords(brand))))
                available.UnionWith(IdentityWords(brand));
            var common = wanted.Count(available.Contains);
            if (common == wanted.Count) return IdentityEvidence.Complete;
            if (common < 2 || common * 4 < wanted.Count * 3) continue;
            // A single shared ingredient is too weak for a multiword dish. A partial match needs its main
            // food phrase and at least three quarters of its identifying words before the margin matters.
            var main = IdentityWords(System.Text.RegularExpressions.Regex.Split(query, @"[,]|\s+(?:with|from|със|с|от)\s+",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase)[0]);
            partial |= main.Count > 0 && main.IsSubsetOf(available);
        }
        return partial && ranked.Count > 1 && score - ranked[1].Score >= 0.1
            ? IdentityEvidence.PartialWithLead : IdentityEvidence.Insufficient;
    }

    /// <summary>
    /// A restaurant's or a maker's dish that the user didn't name and whose own name says more than they wrote: "дюнер"
    /// is not a chain's "Дюнер боул", and a poke bowl is not its "Скини поке бол". What it comes with doesn't count.
    /// </summary>
    private static bool OtherDishOfAMaker(FoodMatch food, string name, string query)
    {
        if (food.Own || food.Category != nameof(FoodCategory.Dishes) || !ProductVariants.UnnamedMaker(food.Name, food.NameBg, food.Brand, query))
        {
            return false;
        }

        var dish = System.Text.RegularExpressions.Regex.Split(name.Split(',')[0], @"\s+(?:with|с|със)\s+", System.Text.RegularExpressions.RegexOptions.IgnoreCase)[0];
        var wanted = IdentityWords(query);
        return Words(dish).Any(w => w.Any(char.IsLetter) && !Descriptors.Contains(w) && !FoodStates.Stated(w) && !Forms(w).Any(wanted.Contains));
    }

    /// <summary>
    /// The typed names to compare with the food's, as the oil rules read them. Each rendering is compared separately,
    /// since the parser's English can bridge a Bulgarian typo or transliteration.
    /// </summary>
    private static List<(string Query, string Name, bool Bulgarian)> Renderings(ParsedFoodItem item, FoodMatch food, string? reading)
    {
        if (!food.Own && ProductVariants.IsUnspecifiedOil(item, reading))
            item = item with { NameEn = ProductVariants.DefaultOilEn };
        else if (ProductVariants.SpecificOilName(item, reading) is { } specific)
        {
            item = item with { NameEn = specific, NameOriginal = specific };
            reading ??= ProductVariants.BulgarianOilAlternate(specific);
        }

        var nameBg = food.NameBg ?? food.Name;
        List<(string, string, bool)> names = [(item.NameEn, food.Name, false), (item.NameOriginal, nameBg, true), (item.NameOriginal, food.Name, false)];
        if (reading is not null) names.Add((reading, nameBg, true));
        if (ProductVariants.WithLatinBrands(item.NameOriginal) is { } latin) names.Add((latin, nameBg, true));
        names.AddRange(new[] { item.NameEn, item.NameOriginal }.Where(typed => ByEnglishName(food, typed) is not null).Select(typed => (typed, food.Translation!, false)));
        return names;
    }

    /// <param name="allForms">Every form the word may meet (<see cref="Forms"/>), for the food's side of a comparison.</param>
    private static HashSet<string> IdentityWords(string name, bool allForms = false) =>
        Words(name).Where(w => w.Any(char.IsLetter) && !Descriptors.Contains(w) && !FoodStates.Stated(w))
            .Select(w => w switch { "yoghurt" => "yogurt", "aubergine" => "eggplant", "courgette" => "zucchini", _ => w })
            .SelectMany(w => allForms ? Forms(w) : [Stem(w)])
            .ToHashSet();

    /// <summary>
    /// The stems a word may meet: its own (<see cref="Stem"/>) and, for Bulgarian, the other side of the "-е" / "-ета"
    /// plural, which <see cref="Stem"/> alone leaves apart: "кюфтета" and "Кюфте", "кебапчета" and "Кебапче" (QA
    /// 2026-11-24: "кюфтета" never reached the "Кюфте" food and became elk patties). The typed side keeps one stem per
    /// word, so a count of matched words stays a count of the user's words.
    /// </summary>
    internal static IEnumerable<string> Forms(string word)
    {
        yield return Stem(word);
        if (!word.Any(c => c is >= 'а' and <= 'я'))
        {
            yield break;
        }

        if (word.Length >= 6 && word.EndsWith("ета", StringComparison.Ordinal))
        {
            yield return Stem(word[..^2]);
        }
        else if (word.Length >= 4 && word.EndsWith('е'))
        {
            yield return Stem(word + "та");
        }
    }

    private static readonly string[] BulgarianEndings = ["ове", "еве", "ът", "ят", "и", "а", "о", "е", "я"];

    /// <summary>
    /// One form per word, so the number or gender the user typed doesn't decide identity: "ябълки" and "Ябълка",
    /// "яйца" and "Яйце", "пилешки" and "Пилешко" agree, while "суши" and "круши" stay different. Bulgarian loses one
    /// plural, article or final vowel ending, keeping at least three letters; English "berry" meets <see cref="Words"/>'
    /// "berri" from "berries".
    /// </summary>
    internal static string Stem(string word)
    {
        if (word.Any(c => c is >= 'а' and <= 'я'))
        {
            var ending = BulgarianEndings.FirstOrDefault(e => word.EndsWith(e, StringComparison.Ordinal) && word.Length - e.Length >= 3);
            return ending is null ? word : word[..^ending.Length];
        }

        return word.Length > 3 && word.EndsWith('y') ? word[..^1] + "i" : word;
    }

    private const string EstimatedNote = "These values are estimated from the recipe, not read from a label.";

    /// <summary>
    /// SPEC 6.1 step 4: when the text gave no amount, a matched food takes the account's last amount, and the note about the
    /// guessed amount gives way to "Your usual amount". An AI estimate takes the last amount logged for the same words. So
    /// does a food the account hasn't logged yet: a dish that was an estimate until the database got it keeps its amount.
    /// An amount the user gave is never replaced.
    /// </summary>
    private async Task UseLastAmountsAsync(List<ParsedFoodItem> items, List<ConfirmItem> result, CancellationToken ct)
    {
        var settled = new HashSet<int>();
        var openMatched = Enumerable.Range(0, result.Count).Where(n => !items[n].AmountGiven && result[n].FoodItemId is not null).ToList();
        if (openMatched.Count > 0)
        {
            var ids = openMatched.Select(n => result[n].FoodItemId!.Value).Distinct().ToList();
            var last = await repeat!.LastAmountsAsync(ids, ct);
            if (last.Count > 0)
            {
                var millilitres = await foods.MillilitreFoodsAsync(last.Keys, ct);
                foreach (var n in openMatched)
                {
                    if (last.TryGetValue(result[n].FoodItemId!.Value, out var grams))
                    {
                        ApplyUsualAmount(items, result, n, grams, millilitres.Contains(result[n].FoodItemId!.Value));
                        settled.Add(n);
                    }
                }
            }
        }

        var open = Enumerable.Range(0, result.Count).Where(n => !items[n].AmountGiven && !settled.Contains(n)).ToList();
        if (open.Count > 0)
        {
            var keysByIndex = open.ToDictionary(n => n, n => new[] { UsualFoods.Key(items[n].NameOriginal), UsualFoods.Key(items[n].NameEn) });
            var phrases = keysByIndex.Values.SelectMany(k => k).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
            var lastEstimates = await repeat!.LastEstimateAmountsAsync(phrases, ct);
            if (lastEstimates.Count == 0) return;
            var millilitres = await foods.MillilitreFoodsAsync(open.Select(n => result[n].FoodItemId).OfType<int>(), ct);
            foreach (var n in open)
            {
                foreach (var key in keysByIndex[n])
                {
                    if (key is not null && lastEstimates.TryGetValue(key, out var found))
                    {
                        // Grams aren't ml. A drink or a soup counts in ml also on a food stored per 100 g.
                        if (result[n].FoodItemId is { } id && (result[n].Liquid || millilitres.Contains(id)) != found.Millilitres) break;
                        ApplyUsualAmount(items, result, n, found.Grams, found.Millilitres);
                        break;
                    }
                }
            }
        }
    }

    private static void ApplyUsualAmount(List<ParsedFoodItem> items, List<ConfirmItem> result, int n, decimal grams, bool millilitres)
    {
        var notes = result[n].Notes
            .Where(note => note.Format != items[n].Assumption && !Portions.Notes.Contains(note.Format))
            .Append(millilitres
                ? new LocalText("Your usual amount, {0} ml", grams.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture))
                : new LocalText("Your usual amount, {0} g", grams.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)))
            .ToList();
        result[n] = result[n] with { Grams = grams, Notes = notes, Count = null, AmountGuessed = false, Liquid = result[n].Liquid || millilitres };
    }

    /// <summary>
    /// The decider's options: the plain trigram matches of the English and the original name, merged by food with
    /// the better similarity, best first. This order is the one measured in the evaluation, on a model that leans to the first.
    /// </summary>
    /// <param name="typed">What the user wrote for the item; a brand in it keeps that brand's products apart (see <see cref="Collapse{T}"/>).</param>
    internal static List<FoodMatch> Shortlist(IEnumerable<FoodMatch> found, string typed = "") =>
        Collapse(found
                .GroupBy(c => c.Id)
                .Select(g => g.MaxBy(c => c.Score)!)
                .OrderByDescending(c => c.Score)
                .ThenBy(c => c.Name.Length)
                .ToList(), c => c, (_, food) => food, typed)
            .Take(ShortlistSize)
            .ToList();

    /// <summary>
    /// Same-named foods as one option. Products from many makers share a plain name (six "Лютеница" rows), and offered
    /// side by side they split the decider's confidence (parse run 22: a pick at 0.14) and leave Rank's pick to whichever
    /// brand sorts first. Unless the user named one of their brands, products without an English name of their own that
    /// share a Bulgarian name go in as one food: the generic food of that name when there is exactly one, otherwise the
    /// product with the middle energy. Foods with English names of their own stay apart (two USDA foods can share a
    /// translation), and so do the account's own foods and shared ones. Nothing is deleted, and a barcode still finds its
    /// product. Each group takes its best member's place; a food listed twice keeps its first place.
    /// </summary>
    internal static List<T> Collapse<T>(IReadOnlyList<T> items, Func<T, FoodMatch> food, Func<T, FoodMatch, T> replace, string typed)
    {
        var seen = new HashSet<int>();
        var unique = items.Where(i => seen.Add(food(i).Id)).ToList();
        var groups = unique.Select(food)
            .Where(Mergeable)
            .GroupBy(f => Key(f.NameBg!))
            .Where(g =>
            {
                var products = g.Count(IsProduct);
                return (products > 1 || (products == 1 && g.Count() == 2))
                    && !g.Any(f => f.Brand is { } brand && Key(brand).Length >= 2 && ProductVariants.NamedBrand(brand, typed));
            })
            .ToDictionary(g => g.Key, g => Representative(g.ToList()));

        var result = new List<T>();
        var placed = new HashSet<string>();
        foreach (var i in unique)
        {
            var f = food(i);
            if (!Mergeable(f) || !groups.TryGetValue(Key(f.NameBg!), out var representative) || (!IsProduct(f) && f.Id != representative.Id))
            {
                result.Add(i);
            }
            else if (placed.Add(Key(f.NameBg!)))
            {
                result.Add(f.Id == representative.Id ? i : replace(i, representative));
            }
        }

        return result;

        static bool Mergeable(FoodMatch f) => !f.Own && !f.ByOther && !string.IsNullOrWhiteSpace(f.NameBg);

        // A product's name is its Bulgarian name; a generic or USDA food has an English one besides.
        static bool IsProduct(FoodMatch f) => string.Equals(f.Name, f.NameBg, StringComparison.OrdinalIgnoreCase);

        static FoodMatch Representative(List<FoodMatch> group)
        {
            var named = group.Where(f => !IsProduct(f)).ToList();
            if (named.Count == 1)
            {
                return named[0];
            }

            var products = group.Where(IsProduct).OrderBy(f => f.KcalPer100g).ThenBy(f => f.Id).ToList();
            return products[(products.Count - 1) / 2];
        }

        static string Key(string s) => string.Join(' ', FoodItemService.SearchWords(s));
    }

    private static MatchCandidate Candidate(FoodMatch f) => new(f.Id, f.Name, f.NameBg, f.Brand, f.Per100);

    /// <summary>Rank's scores, unsorted, across the English search and, for text in another language, the original-name search.</summary>
    private async Task<List<(FoodMatch Food, double Score)>> ScoreAsync(ParsedFoodItem item, CancellationToken ct)
    {
        var typed = Typed(item) + " " + item.Preparation;
        if (ProductVariants.IsUnspecifiedOil(item))
            return await ScoreUnspecifiedOilAsync(item, typed, ct);
        if (ProductVariants.SpecificOilName(item) is { } specific)
        {
            var specificScored = await ScoreLanguageAsync(specific, bulgarian: HasCyrillic(specific), item.State, typed, ct);
            if (ProductVariants.BulgarianOilAlternate(specific) is { } alt)
                specificScored.AddRange(await ScoreLanguageAsync(alt, bulgarian: true, item.State, typed, ct));
            return specificScored;
        }
        var scored = await ScoreLanguageAsync(item.NameEn, bulgarian: false, item.State, typed, ct, item.NameOriginal);
        if (!string.Equals(item.NameOriginal, item.NameEn, StringComparison.OrdinalIgnoreCase))
            scored.AddRange(await ScoreLanguageAsync(item.NameOriginal, bulgarian: true, item.State, typed, ct, item.NameEn));
        if (ProductVariants.WithLatinBrands(item.NameOriginal) is { } latin)
            scored.AddRange(await ScoreLanguageAsync(latin, bulgarian: true, item.State, typed, ct, item.NameEn));
        return scored;
    }

    private async Task<List<(FoodMatch Food, double Score)>> ScoreUnspecifiedOilAsync(ParsedFoodItem item, string typed, CancellationToken ct)
    {
        var scored = await ScoreLanguageAsync(ProductVariants.DefaultOilEn, bulgarian: false, item.State, typed, ct);
        // A user's own food literally named "Vegetable oil" or "Олио" still matches its own words while shared foods
        // default to sunflower oil.
        foreach (var query in new[] { item.NameEn, item.NameOriginal }.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            foreach (var food in await foods.SearchAsync(query, 20, MatchThreshold, ct, includeBrand: true))
            {
                if (!food.Own) continue;
                var bg = !string.IsNullOrWhiteSpace(food.NameBg) && HasCyrillic(query);
                scored.Add((food, Rank(food, query, item.State, bg)));
            }
        }

        return scored;
    }

    /// <param name="other">The item's other name: a brand's product that one name finds is compared with both by its English name ("dark toblerone" is "dark chocolate, Toblerone").</param>
    private async Task<List<(FoodMatch Food, double Score)>> ScoreLanguageAsync(string query, bool bulgarian, FoodState state, string typed, CancellationToken ct, string? other = null)
    {
        var scored = new List<(FoodMatch Food, double Score)>();
        var lookup = ProductVariants.LookupName(query);
        foreach (var food in await foods.SearchAsync(bulgarian ? lookup : FoodWords(query), 120, MatchThreshold, ct, includeBrand: true))
        {
            if (Fits(food, query, bulgarian)) scored.Add((food, Rank(food, query, state, bulgarian)));
            foreach (var name in new[] { query, other }.OfType<string>())
            {
                if (ByEnglishName(food, name) is { } english && Fits(english, name, bulgarian: false)) scored.Add((food, Rank(english, name, state)));
            }
        }

        return scored;

        bool Fits(FoodMatch food, string query, bool bulgarian)
        {
            var name = bulgarian ? food.NameBg : food.Name;
            return !string.IsNullOrWhiteSpace(name) && !MatchesOnlyItsUse(food, query, bulgarian)
                && !UnrequestedCanned(food, typed)
                && ProductVariants.Compatible(name, food.Brand, query)
                && (bulgarian || !ProductVariants.MatchesOnlyItsMaker(food.Name, FoodWords(query)));
        }
    }

    /// <summary>A shop product under its English name, when what was typed names it (<see cref="ProductVariants.Names"/>); otherwise null.</summary>
    private static FoodMatch? ByEnglishName(FoodMatch food, string query) =>
        food.Translation is { } english && ProductVariants.Names(food, query) ? food with { Name = english } : null;

    private static readonly string[] CannedRequestWords =
        ["canned", "tinned", "jarred", "syrup", "water pack", "juice pack", "консерв", "компот", "сироп", "буркан"];

    private static readonly string[] FreshRequestWords =
        ["fresh", "пресен", "прясна", "прясно", "пресни"];

    /// <summary>
    /// Canned fruit in water/juice/syrup and canned entrees, salads or soups are not substitutes for fresh or homemade
    /// foods unless the user asked for canned (feedback #6: "600g fruit salad" became "Плодова салата, консерва във вода"
    /// even after the decider said none). Pantry staples normally sold tinned (tomato sauce, anchovies, sauerkraut) stay.
    /// </summary>
    internal static bool UnrequestedCanned(FoodMatch food, string typed)
    {
        if (food.Own)
        {
            return false;
        }

        var foodNames = (food.Name + " | " + food.NameBg).ToLowerInvariant();
        if (!foodNames.Contains("canned") && !foodNames.Contains("консерв"))
        {
            return false;
        }

        var q = typed.ToLowerInvariant();
        if (CannedRequestWords.Any(q.Contains))
        {
            return false;
        }

        if (FreshRequestWords.Any(w => Words(q).Contains(w)))
        {
            return true;
        }

        return foodNames.Contains("water pack") || foodNames.Contains("juice pack") || foodNames.Contains("syrup")
            || foodNames.Contains("консерва във вода") || foodNames.Contains("консерва в плодов сок") || foodNames.Contains("сироп")
            || foodNames.Contains("canned entree")
            || foodNames.Contains("salad") || foodNames.Contains("салата")
            || foodNames.Contains("soup") || foodNames.Contains("супа");
    }

    /// <summary>Rank's candidates, best first.</summary>
    private static List<(FoodMatch Food, double Score)> Top(List<(FoodMatch Food, double Score)> scored, ParsedFoodItem item, int take, out FoodMatch? excludedSource, string? reading = null)
    {
        var typed = Typed(item, reading);
        var cyrillic = BulgarianLatin.ToCyrillic(item.NameOriginal);
        var sorted = scored.Where(x => !IsOnlyServedWith(x.Food, item, reading) && !IsRawCutFor(item, x.Food)).OrderByDescending(x => x.Score).ToList();
        // When the best is only what the drink or soup is made from, the next one is no better for it: after cocoa powder came
        // cocoa butter, and after chicken broth came dry noodle mix. Only the same kind of food ("Soup, ...") or one called
        // what was typed takes its place, no denser than a drink or soup, and for a drink powder only another drink.
        excludedSource = sorted.Count > 0 && IsOnlyItsSource(sorted[0].Food, item, typed, cyrillic) ? sorted[0].Food : null;
        var source = excludedSource;
        sorted.RemoveAll(x => IsOnlyItsSource(x.Food, item, typed, cyrillic) || ExcludedAsStandIn(x.Food, source, item, typed, cyrillic));
        var bestById = sorted.GroupBy(x => x.Food.Id).ToDictionary(g => g.Key, g => g.First().Score);
        // A stable sort keeps the first of equal scores first, as MaxBy did. Same-named products are grouped before
        // taking, so Rank's pick is the group's representative, not whichever brand sorted first. Each representative
        // keeps its own score so a product without an English name cannot carry a raw generic past a cooked match.
        return Collapse(sorted, x => x.Food, (_, food) => (food, bestById[food.Id]), typed)
            .OrderByDescending(x => x.Score)
            .Take(take).ToList();
    }

    /// <summary>What the user wrote for the item, with its Cyrillic reading when one was searched and its brands in Latin letters, so a brand in any of them counts.</summary>
    private static string Typed(ParsedFoodItem item, string? reading = null) =>
        string.Join(' ', new[] { item.NameOriginal, item.NameEn, reading, ProductVariants.WithLatinBrands(item.NameOriginal) }.OfType<string>());

    /// <summary>The grams for an item on this food (<see cref="Portions.For"/>), whether they are a guess, and a note on how they were reached.</summary>
    private static (decimal Grams, bool Guessed) Portion(ParsedFoodItem item, FoodMatch food, List<LocalText> notes)
    {
        var portion = Portions.For(item, food.Weights, food.PerMillilitre ? FoodUnit.Millilitres : FoodUnit.Grams);
        if (portion.Basis == PortionBasis.Count)
        {
            // The parser's assumption was about the grams it guessed, which the food's own weight now replaces.
            notes.RemoveAll(n => n.Format == item.Assumption);
        }

        if (portion.Note is { } note)
        {
            notes.Add(note);
        }

        var guessed = !item.GramsStated && (!item.AmountGiven || portion.Basis == PortionBasis.Parser);
        return (portion.Grams, guessed);
    }

    private static readonly HashSet<string> FoodNoteFormats =
    [
        AiValuesNote,
        "The detailed estimate didn't come back, so these are rough numbers. Check them.",
        MacrosNote,
        EstimatedNote,
        CookedNote,
        DryNote,
        "Your usual amount, {0} g",
        "Your usual amount, {0} ml",
        Portions.PieceNote,
        Portions.PackNote,
        Portions.ServingNote,
        Portions.PieceVolumeNote,
        Portions.PackVolumeNote,
        Portions.ServingVolumeNote,
    ];

    /// <summary>Notes that explain an estimated/guessed amount (shown beside the grams field rather than under the database name).</summary>
    public static bool IsAmountGuessNote(LocalText note) => !FoodNoteFormats.Contains(note.Format);

    /// <summary>The food's main word (before the first comma, in USDA's naming) is one the user wrote.</summary>
    internal static bool HeadMatches(FoodMatch food, string query, bool bulgarian = false)
    {
        var head = Head((bulgarian ? food.NameBg ?? "" : food.Name).ToLowerInvariant());
        var queryWords = Words(query).ToHashSet();
        return head.Count > 0 && head.Any(queryWords.Contains);
    }

    /// <summary>
    /// The main food words: before the first comma (USDA's naming) and before "for" or "за", which says what the
    /// food is used for ("Пилешко месо за дюнер" is meat, not a doner). A Latin word in a Bulgarian name is what the product
    /// is called, also there: "Крем за мазане Lotus Biscoff" is Biscoff.
    /// </summary>
    private static List<string> Head(string name)
    {
        var words = Words(name.Split(',')[0]).ToList();
        var use = words.FindIndex(w => w is "for" or "за");
        if (use <= 0) return words;
        return words.Exists(HasCyrillic) ? [.. words[..use], .. words[use..].Where(w => !HasCyrillic(w) && w.Any(char.IsLetter))] : words[..use];
    }

    /// <summary>
    /// The user's words appear in the food's name only after "for" or "за": the food is something used for what they
    /// ate, not that food (feedback #4: a "голям дюнер" became the BIM doner meat).
    /// </summary>
    internal static bool MatchesOnlyItsUse(FoodMatch food, string query, bool bulgarian = false)
    {
        var name = (bulgarian ? food.NameBg ?? "" : food.Name).ToLowerInvariant().Replace(',', ' ');
        var words = Words(name).ToList();
        var use = words.FindIndex(w => w is "for" or "за");
        if (use <= 0)
        {
            return false;
        }

        var queryWords = Words(query).ToHashSet();
        return !Head(name).Any(queryWords.Contains) && words[(use + 1)..].Any(queryWords.Contains);
    }

    /// <summary>
    /// The account's own "Chicken breast", raw as every plain cut that doesn't say, for one that was cooked. Not its
    /// "Chicken breast curry": only a name that is the cut and nothing more.
    /// </summary>
    private static bool IsRawCutFor(ParsedFoodItem item, FoodMatch food) =>
        food.Own && FoodStates.IsPlainMeat(food.Name) && RepeatLoggingService.Contradicts(item, food);

    private static bool IsOnlyItsSource(FoodMatch food, ParsedFoodItem item, string typed, string? cyrillic) =>
        IsPowderFor(item, food, cyrillic) || IsItsBroth(food, typed);

    private static bool ExcludedAsStandIn(FoodMatch food, FoodMatch? source, ParsedFoodItem item, string typed, string? cyrillic) =>
        source is not null && !food.Own
        && ((ExpectsPrepared(item, cyrillic)
                ? Solids(food) > 30
                    || item.Liquid && !IsSoup(item, cyrillic) && !Broth().IsMatch(typed) && !IsDrink(food) && !SameKind(food, source)
                : IsSoup(item, cyrillic) && Solids(source) > 30 && Solids(food) <= 30)
            || !IsCalled(food, item, cyrillic) && !SameKind(food, source));

    /// <summary>The item is a prepared drink or soup, not an explicit dry mix, powder, or weighed instant soup.</summary>
    private static bool ExpectsPrepared(ParsedFoodItem item, string? reading = null)
    {
        var written = string.IsNullOrWhiteSpace(item.NameOriginal) ? item.NameEn : item.NameOriginal + " " + reading;
        if (item.Liquid) return !Powder().IsMatch(written);
        var soupText = written + " " + item.NameEn;
        return IsSoup(item, reading) && !Powder().IsMatch(soupText) && !Instant().IsMatch(soupText);
    }

    private static bool IsDrink(FoodMatch food) =>
        food.Category == nameof(FoodCategory.Drinks)
        || food.Name.StartsWith("Milk,", StringComparison.OrdinalIgnoreCase)
        || DrinkWord().IsMatch(food.Name + " " + food.NameBg);

    [System.Text.RegularExpressions.GeneratedRegex(@"\b(?:beverage|drink|shake|smoothie|напитк\p{L}*|шейк\p{L}*|смути)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex DrinkWord();

    private static bool IsSoup(ParsedFoodItem item, string? reading = null)
    {
        return SaysSoup(item.NameOriginal) || SaysSoup(item.NameEn) || reading is not null && SaysSoup(reading);

        static bool SaysSoup(string name) => !string.IsNullOrWhiteSpace(name)
            && SoupWord().IsMatch(ForUse().Split(name)[0])
            && !SoupModifier().IsMatch(name);
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\s+(?:for|за)\s+", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex ForUse();

    [System.Text.RegularExpressions.GeneratedRegex(@"\bsoup\s+(?:crackers?|noodles?|croutons?|bones?|dumplings?|spoons?|paste|base|seasoning)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex SoupModifier();

    [System.Text.RegularExpressions.GeneratedRegex(@"\b(?:soups?|суп(?:а|и|ата|ите)|чорб(?:а|и|ата|ите))\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex SoupWord();

    /// <summary>
    /// The item is a drink (in ml) or a soup (in ml, or named as one) and the food is what it is made from, with over 30 g
    /// of protein, carbs and fat in 100 g: "Cocoa, dry powder", a stock cube, a dry soup mix, a frozen concentrate, instant
    /// coffee, a protein, or a shop's drink or soup packet with over 75 g / 70 g, which no prepared drink or soup has. Not
    /// when the user wrote that it is the powder (or weighed an instant soup in grams); the parser's English may say so by itself.
    /// </summary>
    private static bool IsPowderFor(ParsedFoodItem item, FoodMatch food, string? reading = null)
    {
        var solids = Solids(food);
        if (food.Own || solids <= 30 || !ExpectsPrepared(item, reading)) return false;
        var names = food.Name + " | " + food.NameBg;
        return Powder().IsMatch(names) && !Prepared().IsMatch(food.Name) || Broth().IsMatch(names)
            || SoldAsPowder().IsMatch(names)
            || solids > 75 && food.Category == nameof(FoodCategory.Drinks)
            || solids > 70 && food.Category == nameof(FoodCategory.Dishes) && SoupWord().IsMatch(names);
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\b(?:instant|инстантн\p{L}*|разтворим\p{L}*)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex Instant();

    [System.Text.RegularExpressions.GeneratedRegex(@"\b(?:dry|dried|dehydrated|freeze[- ]?dried|powder|powdered|cubed|cubes?|mix|concentrate|на прах|прахообраз\p{L}*|сух[аои]?|(?:из)?сушен\p{L}*|лиофилизир\p{L}*|дехидратир\p{L}*|обезводнен\p{L}*|кубче\p{L}*|концентрат)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex Powder();

    [System.Text.RegularExpressions.GeneratedRegex(@"(?<!\bnot )\b(?:prepared|reconstituted|diluted)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex Prepared();

    [System.Text.RegularExpressions.GeneratedRegex(@"\b(?:instant|инстантн\p{L}*|разтворим\p{L}*|protein|протеин\p{L}*|whey|суроватъч\p{L}*|isolate|изолат\p{L}*|casein|казеин\p{L}*)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex SoldAsPowder();

    private static decimal Solids(FoodMatch food) => food.ProteinPer100g + food.CarbsPer100g + food.FatPer100g;

    private static bool SameKind(FoodMatch food, FoodMatch other) => Head(food.Name.ToLowerInvariant()).SequenceEqual(Head(other.Name.ToLowerInvariant()));

    /// <summary>What was typed is in the food's main name, before what it is made from: "Soy sauce made from hydrolyzed vegetable protein" is no protein.</summary>
    private static bool IsCalled(FoodMatch food, ParsedFoodItem item, string? cyrillic)
    {
        food = food with { Name = MadeFrom().Split(food.Name)[0], NameBg = food.NameBg is { } name ? MadeFrom().Split(name)[0] : null };
        return HeadMatches(food, item.NameEn) || HeadMatches(food, item.NameOriginal) || HeadMatches(food, item.NameOriginal, bulgarian: true)
            || cyrillic is not null && HeadMatches(food, cyrillic, bulgarian: true);
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\s(?:made|from|with|от|с|със)\s", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex MadeFrom();

    /// <summary>The food is a broth and nobody typed one: a vegetable soup is not "Soup, vegetable broth", which has 5 kcal.</summary>
    private static bool IsItsBroth(FoodMatch food, string typed) =>
        !food.Own && Broth().IsMatch(Company().Split(food.Name)[0]) && !Broth().IsMatch(typed);

    [System.Text.RegularExpressions.GeneratedRegex(@"(?<!\bno )\b(?:broth|bouillon|stock|consomm[eé]|бульон\p{L}*|консоме)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex Broth();

    // "Салата с риба тон и киноа" is "риба тон с киноа" on a plate: these words only say how it is served.
    private static readonly HashSet<string> ServedAs = new[] { "салата", "ястие", "порция", "купа", "salad", "dish", "meal", "bowl" }.Select(Stem).ToHashSet();

    // Where it was cooked is not what it is: "сирене на фурна" is not "Макарони на фурна със сирене".
    private static readonly HashSet<string> CookedOn = ["фурна", "скара", "тиган", "oven", "grill", "pan"];

    /// <summary>
    /// The user's words appear in the food's name only after "with" or "с": a dish that food is served in, not that food.
    /// "Кебапче" is not a "Хот дог с кебапче", nor "луканка" a sandwich with it. All the item's names count, so one that
    /// names the dish itself keeps it, also in brackets: "Potatoes baked with minced meat (moussaka)". A "with" of the
    /// user's own keeps it too when they wrote a word the dish doesn't have after its own: they named a dish, and its
    /// first word may only be misspelled. "Орехи с мед" has no such word, so it is not the pancake with both.
    /// </summary>
    private static bool IsOnlyServedWith(FoodMatch food, ParsedFoodItem item, string? reading)
    {
        bool part = false, parts = false, dish = false;
        foreach (var (query, name, _) in Renderings(item, food, reading))
        {
            var other = Brackets().Matches(name).Select(m => m.Value).Where(b => !Words(b).Any(Joins)).ToList();
            var words = Words(Brackets().Replace(name, m => other.Contains(m.Value) ? " " : m.Value)).ToList();
            var company = words.FindIndex(Joins) is var i && i > 0 ? i : words.Count;
            var queryWords = Words(query).ToList();
            var wanted = queryWords.Where(w => !Descriptors.Contains(w) && !FoodStates.Stated(w) && !CookedOn.Contains(w)).Select(Stem).ToHashSet();
            bool Meets(string word) => Forms(word).Any(wanted.Contains);
            if (words[..company].Exists(Meets) || other.SelectMany(Words).Any(Meets)) return false;
            if (!words[company..].Exists(Meets)) continue;
            // A last "с" is no "with": "витамин С".
            if (queryWords.FindIndex(Joins) is not (> 0 and var with) || with == queryWords.Count - 1) part = true;
            else if (wanted.IsSubsetOf(words[company..].SelectMany(Forms)) && !words[..company].TrueForAll(w => ServedAs.Contains(Stem(w)))) parts = true;
            else dish = true;
        }

        return parts || part && !dish;

        static bool Joins(string word) => word is "with" or "с" or "със";
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\([^()]*\)")]
    private static partial System.Text.RegularExpressions.Regex Brackets();

    /// <summary>A database food: the row takes its name, so the log says which food the numbers are (a namer may shorten it later).</summary>
    private static ConfirmItem Matched(ParsedFoodItem item, FoodMatch food, (decimal Grams, bool Guessed) portion, Confidence confidence, List<LocalText> notes, string? matchModel)
    {
        var name = food.DisplayName.Length > 200 ? food.DisplayName[..200] : food.DisplayName;
        if (food.ValuesEstimated)
        {
            notes.Add(new LocalText(EstimatedNote));
        }

        return new ConfirmItem(name, portion.Grams, food.Per100, food.Id, food.DisplayName, confidence, notes, matchModel,
            Typed: Description(item), State: FoodStates.FromName(food.Name, food.NameBg),
            MatchedNameEn: food.DisplayName == food.Name ? null : food.Name, Count: Counted(item), Own: food.Own, AmountGuessed: portion.Guessed,
            Liquid: item.Liquid);
    }

    private static CountedAmount? Counted(ParsedFoodItem item) =>
        !item.GramsStated && item.Units is { } units && units > 0 ? new CountedAmount(units, item.CountOf ?? CountUnit.Piece) : null;

    /// <summary>An estimate row's note that its numbers are the AI's; Check foods says it in the card's source note instead.</summary>
    public const string AiValuesNote = "No database match, so these numbers are the AI's estimate.";

    private const string MacrosNote = "The calories don't add up from the macros.";

    /// <summary>
    /// No database food: the parser's own numbers, marked Low, until the estimator replaces them (<see cref="WithEstimate"/>).
    /// The name is what the user typed, starting with a capital like the database names.
    /// </summary>
    private static ConfirmItem Estimate(ParsedFoodItem item, List<LocalText> notes, string? matchModel)
    {
        notes.Add(new LocalText(AiValuesNote));
        if (FoodMath.MacrosDisagree(item.Estimated))
        {
            notes.Add(new LocalText(MacrosNote));
        }

        var typed = Description(item);
        return new ConfirmItem(FoodText.Capitalize(typed), item.Grams, item.Estimated, null, null, Confidence.Low, notes, matchModel, Typed: typed, State: item.State,
            Status: FoodNaming.AcceptStatus(item.Preparation, item.State), Count: Counted(item), AmountGuessed: !item.GramsStated, Liquid: item.Liquid);
    }

    /// <summary>An estimate row with the estimator's values instead of the parser's; the macros note follows the new values.</summary>
    public static ConfirmItem WithEstimate(ConfirmItem row, Per100g values, string model) => row with
    {
        Per100 = values,
        EstimateModel = model,
        Notes = [.. row.Notes.Where(n => n.Format != MacrosNote), .. FoodMath.MacrosDisagree(values) ? [new LocalText(MacrosNote)] : Array.Empty<LocalText>()],
    };

    /// <summary>
    /// An estimate row the estimator was asked about but gave no usable values for: it keeps the parser's guess, which
    /// is rougher, and says so (QA 2026-11-24 M2: two timeouts left rows looking estimated as usual).
    /// </summary>
    public static ConfirmItem WithoutEstimate(ConfirmItem row) => row with
    {
        Notes = [.. row.Notes, new LocalText("The detailed estimate didn't come back, so these are rough numbers. Check them.")],
    };

    /// <summary>
    /// Trigram similarity ties often (many USDA names contain "chicken" and "breast"), so the ranking adds:
    /// the user's own foods first; USDA's main food word (before the first comma) being one the user wrote;
    /// how many of the user's words appear; the right raw or cooked state; and fewer niche variants.
    /// </summary>
    internal static double Rank(FoodMatch food, string query, FoodState state, bool bulgarian = false)
    {
        var name = (bulgarian ? food.NameBg ?? "" : food.Name).ToLowerInvariant();
        var isStaple = FoodStates.Staple(food.Name) is not null || FoodStates.Staple(food.NameBg) is not null;
        var isMeat = !isStaple && !food.Own && (FoodStates.Meat(food.Name) is not null || FoodStates.Meat(food.NameBg) is not null);
        var nameState = isStaple
            ? FoodStates.OfStaple(food.Name, food.NameBg, food.KcalPer100g)
            : isMeat
                ? FoodStates.OfMeat(food.Name, food.NameBg)
                : FoodStates.FromName(food.Name, food.NameBg);
        var cooked = nameState == FoodState.Cooked;
        var raw = nameState == FoodState.Raw;
        var stateMismatch = state == FoodState.Raw && cooked || state == FoodState.Cooked && raw;
        var score = food.Score + (food.Own ? 0.15 : 0);

        // Bulgarian words are compared by stem and plural form (Forms), so "кюфтета" meets "Кюфте" and "ябълки" "Ябълка".
        var queryWords = (bulgarian ? Words(query).Select(Stem) : Words(query)).ToHashSet();
        var nameWords = Words(name).ToList();
        bool Meets(string nameWord) => bulgarian ? Forms(nameWord).Any(queryWords.Contains) : queryWords.Contains(nameWord);
        bool Named(string queryWord) => nameWords.Any(w => bulgarian ? Forms(w).Contains(queryWord) : w == queryWord);
        if (!stateMismatch && queryWords.Count > 0 && nameWords.All(w => Meets(w) || w is "of" or "and" or "и") && queryWords.All(Named))
        {
            // Exactly the food the user named, e.g. "Боб чорба" for "боб чорба". Its spelling is as close as any then:
            // "кюфтета" is the plain "Кюфте" as much as a maker's "Кюфтета".
            score += 0.3 + Math.Max(0, 1 - food.Score);
        }

        var head = Head(name);
        if (head.Count > 0 && head.All(Meets))
        {
            score += 0.2;
        }
        else if (head.Count > 0 && Meets(head[0]))
        {
            score += 0.1;
        }
        else if (bulgarian && head.Count > 0 && !head.Any(Meets) && nameWords.Any(Meets))
        {
            // The user's word is only a detail of another food: "кюфтета" in "Еленско месо, кайма, кюфтета, печени"
            // (USDA's elk patties) is not the кюфте the user ate.
            score -= 0.2;
        }

        // A brand nobody wrote is not the plain food.
        if (!bulgarian && NamesOtherBrand(food, query))
        {
            score -= 0.15;
        }

        // The same for a product whose name ends in its maker ("Пилешко филе на скара, Медковец"): the plain food comes first.
        // One that only has a brand differs by less, enough for the plain food of the same name to stay ahead of it.
        if (!food.Own && ProductVariants.UnnamedMaker(food.Name, food.NameBg, food.Brand, query))
        {
            score -= 0.15;
        }
        else if (!food.Own && FoodItemService.IsProduct(food) && !ProductVariants.NamedBrand(food.Brand, query))
        {
            score -= 0.05;
        }

        // A word in the main food name the user didn't write is a variety they didn't ask for: "wild rice" for "rice".
        score -= head.Count(w => !Meets(w)) > 0 && head.Any(Meets) ? 0.15 : 0;

        score += queryWords.Count == 0 ? 0 : 0.2 * queryWords.Count(Named) / queryWords.Count;
        // A niche word the user didn't write (asking for "dried apricots" is fine) counts against the entry.
        var q = query.ToLowerInvariant();
        score -= Niche.Count(n => name.Contains(n) && !q.Contains(n.Trim())) * 0.15;
        score += state switch
        {
            FoodState.Raw when raw => 0.1,
            FoodState.Raw when cooked => -0.2,
            FoodState.Cooked when cooked => 0.1,
            FoodState.Cooked when raw => -0.2,
            FoodState.NotApplicable when raw && !isStaple => 0.05, // fruit and vegetables are usually eaten as they are
            _ => 0,
        };

        // Shorter names are usually the plain version of a food rather than a niche variant.
        return score + ProductVariants.Adjustment(name, food.Brand, query) - name.Length / 2000.0;
    }

    /// <summary>USDA writes brands in capitals ("UNCLE BENS"), and none of this food's is in the text.</summary>
    private static bool NamesOtherBrand(FoodMatch food, string text) =>
        Capitals().Matches(food.Name) is { Count: > 0 } brands && !brands.Any(m => text.Contains(m.Value, StringComparison.OrdinalIgnoreCase));

    [System.Text.RegularExpressions.GeneratedRegex(@"\b\p{Lu}{3,}\b")]
    private static partial System.Text.RegularExpressions.Regex Capitals();

    /// <summary>
    /// The text to look candidates up by: the food words without "cooked", "raw" and the like. With them, every cooked
    /// food in the database scored high on that one word and crowded the food itself out ("cooked rice" found cooked
    /// lamb before white rice). The state still counts in <see cref="Rank"/>.
    /// </summary>
    internal static string FoodWords(string text)
    {
        text = ProductVariants.LookupName(text);
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var kept = words.Where(w => !CookedWords.Contains(w.ToLowerInvariant()) && !w.Equals("raw", StringComparison.OrdinalIgnoreCase)).ToList();
        return kept.Count == 0 ? text : string.Join(' ', kept);
    }

    /// <summary>Lower-case words with a plural "s" or "es" removed, so "bananas" matches "banana".</summary>
    internal static IEnumerable<string> Words(string text) =>
        text.ToLowerInvariant()
            .Split([' ', ',', '(', ')', '-', '/'], StringSplitOptions.RemoveEmptyEntries)
            .Select(w => w.EndsWith("oes") || w.EndsWith("ies") ? w[..^2] : w.EndsWith('s') && w.Length > 3 ? w[..^1] : w);

    private static string Description(ParsedFoodItem item)
    {
        // A model sometimes repeats the amount in the name; the grams are shown beside it, so it goes.
        var text = Plate.Core.Text.FoodText.StripAmount(item.NameOriginal.Length > 0 ? item.NameOriginal : item.NameEn);
        if (!string.IsNullOrEmpty(item.Preparation) && !text.Contains(item.Preparation, StringComparison.OrdinalIgnoreCase))
        {
            text = $"{text}, {item.Preparation}";
        }

        return text.Length > 200 ? text[..200] : text;
    }
}
