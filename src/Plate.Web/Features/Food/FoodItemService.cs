using System.Globalization;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Web.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Plate.Web.Features.Food;

/// <summary>A food from a name search, with how closely it matched (0 to 1).</summary>
/// <param name="ByOther">A shared manual food another account added (SPEC 7); says nothing about who.</param>
/// <param name="Source">The food's <see cref="FoodSource"/> as the column stores it ("Usda"); Check foods names it after a food is changed.</param>
/// <param name="Category">Its <see cref="FoodCategory"/>, as the column stores it.</param>
/// <param name="Translation">A shop product's English name, from the matcher's search, which has its package name in <paramref name="Name"/>.</param>
public record FoodMatch(int Id, string Name, string? NameBg, string? Brand, decimal KcalPer100g, decimal ProteinPer100g, decimal CarbsPer100g, decimal FatPer100g, decimal? FiberPer100g, decimal? SaturatedFatPer100g, decimal? DefaultServingGrams, bool Own, bool ByOther, double Score,
    decimal? PieceGrams = null, decimal? PackGrams = null, bool ValuesEstimated = false, bool PerMillilitre = false, string? Source = null, string? Category = null, string? Translation = null)
{
    public Per100g Per100 => new(KcalPer100g, ProteinPer100g, CarbsPer100g, FatPer100g, FiberPer100g, SaturatedFatPer100g);

    /// <summary>The food's unit; the search SQL reads it as <see cref="PerMillilitre"/>, since the column is text.</summary>
    public FoodUnit Unit => PerMillilitre ? FoodUnit.Millilitres : FoodUnit.Grams;

    public UnitWeights Weights => new(PieceGrams, PackGrams, DefaultServingGrams);

    /// <summary>The amount to offer when the account has never logged it.</summary>
    public decimal StartGrams => StartAmount.For(DefaultServingGrams, PieceGrams, Enum.TryParse<FoodCategory>(Category, out var category) ? category : null);

    /// <summary>The Bulgarian name for a Bulgarian interface when there is one.</summary>
    public string DisplayName => Localization.Localizer.IsBulgarian && !string.IsNullOrEmpty(NameBg) ? NameBg : Name;
}

public record BarcodeResult(LookupStatus Status, FoodItem? Item);

/// <summary>A database food as Check foods describes it (<see cref="FoodItemService.ReviewFoodsAsync"/>).</summary>
/// <param name="Own">The account's own food (a manual food or recipe it keeps for itself).</param>
public record ReviewFood(FoodUnit Unit, FoodSource Source, bool Own, UnitWeights Weights);

/// <param name="Missing">Products without a category before this run.</param>
/// <param name="Asked">Those Open Food Facts was asked about.</param>
public record CategoryFill(int Missing, int Asked, int Filled, bool RateLimited);

public record BarcodeRefreshResult(LookupStatus Status, FoodItem? Item, string? OldName, string? OldNameBg, bool Updated);

public class FoodItemService(AppDbContext db, ICurrentUser currentUser, IFoodDatabase foodDatabase, FoodSearchIndex? index = null)
{
    private FoodCatalogue? scopeCatalogue;
    private bool inSearchScope;
    private string? activeThreshold;
    private Dictionary<(string Query, int Take, double MinScore, bool IncludeBrand), List<FoodMatch>>? searchScopeCache;

    /// <summary>The names in memory; null inside a caller's transaction, whose uncommitted foods only the database knows.</summary>
    private async Task<FoodCatalogue?> CatalogueAsync(CancellationToken ct) =>
        index is null || db.Database.CurrentTransaction is not null
            ? null
            : scopeCatalogue ?? await index.CurrentAsync(db, ct);

    internal bool InTransaction => db.Database.CurrentTransaction is not null;

    /// <summary>
    /// Runs a batch of read-only <see cref="SearchAsync"/> calls inside one search scope, reusing the loaded catalogue
    /// (or, when falling back to SQL, a Postgres transaction/savepoint with <c>pg_trgm.word_similarity_threshold</c>)
    /// and deduplicating identical queries within the batch. Never hold this scope open across HTTP calls.
    /// </summary>
    public async Task<T> RunInSearchScopeAsync<T>(Func<Task<T>> work, CancellationToken ct)
    {
        if (inSearchScope)
        {
            return await work();
        }

        if (await CatalogueAsync(ct) is { } catalogue)
        {
            inSearchScope = true;
            scopeCatalogue = catalogue;
            searchScopeCache = new();
            try
            {
                return await work();
            }
            finally
            {
                inSearchScope = false;
                scopeCatalogue = null;
                searchScopeCache = null;
            }
        }

        var existing = db.Database.CurrentTransaction;
        await using var owned = existing is null ? await db.Database.BeginTransactionAsync(ct) : null;
        if (existing is not null) await existing.CreateSavepointAsync("FoodSearchBatch", ct);
        inSearchScope = true;
        activeThreshold = null;
        searchScopeCache = new();
        try
        {
            return await work();
        }
        finally
        {
            inSearchScope = false;
            activeThreshold = null;
            searchScopeCache = null;
            if (existing is not null)
            {
                await existing.RollbackToSavepointAsync("FoodSearchBatch", CancellationToken.None);
                await existing.ReleaseSavepointAsync("FoodSearchBatch", CancellationToken.None);
            }
        }
    }

    /// <summary>
    /// The user's own foods first, then shared ones (USDA, Open Food Facts cache, manual barcode items),
    /// ranked by trigram word similarity of the English or Bulgarian name.
    /// For the matcher, which knows a product by the name on its package: the English one is mostly a translation for the
    /// Search tab, and hundreds of "Yogurt" and "Kashkaval" would crowd out the plain food and the user's own.
    /// </summary>
    public async Task<List<FoodMatch>> SearchAsync(string query, int take, double minScore, CancellationToken ct, bool includeBrand = false)
    {
        var q = query.Trim();
        if (q.Length < 2)
        {
            return [];
        }

        var cacheKey = (q, take, minScore, includeBrand);
        if (searchScopeCache is not null && searchScopeCache.TryGetValue(cacheKey, out var cached))
        {
            return [.. cached];
        }

        // Raw SQL bypasses the global query filter, so ownership is checked explicitly here.
        var userId = currentUser.UserId ?? "";
        var brandTokens = includeBrand ? ProductVariants.BrandTokens(q) : [];
        var useBrand = includeBrand && brandTokens.Length > 0;
        var results = minScore is > 0 and <= 1 && await CatalogueAsync(ct) is { } catalogue
            ? catalogue.Search(q, take, minScore, useBrand ? brandTokens : [], userId)
            : await WithWordSimilarityAsync(minScore, indexed => (indexed, useBrand) switch
        {
            // Keep indexed predicates free of runtime boolean gates (NOT @indexed / @includeBrand): once Npgsql
            // auto-prepares a query, Postgres plans those gates as a Seq Scan instead of using the GIN trigram indexes.
            // OFFSET 0 keeps Postgres from merging the score into the outer query, where it would work it out twice for
            // every row that matches: once to filter and once to return.
            (true, false) => db.Database.SqlQuery<FoodMatch>($"""
                SELECT f."Id", n."Name", f."NameBg", f."Brand", f."KcalPer100g", f."ProteinPer100g", f."CarbsPer100g", f."FatPer100g",
                       f."FiberPer100g", f."SaturatedFatPer100g", f."DefaultServingGrams", f."OwnerUserId" IS NOT NULL AS "Own",
                       (f."Source" = 'Manual' AND f."OwnerUserId" IS NULL AND f."AddedByUserId" IS NOT NULL AND f."AddedByUserId" <> {userId}) AS "ByOther",
                       score.value::float8 AS "Score",
                       f."PieceGrams", f."PackGrams", f."ValuesEstimated", f."Unit" = 'Millilitres' AS "PerMillilitre", f."Source", f."Category", NULLIF(f."Name", n."Name") AS "Translation"
                FROM "FoodItems" f
                CROSS JOIN LATERAL (SELECT CASE WHEN f."Source" = 'OpenFoodFacts' THEN COALESCE(f."NameBg", f."Name") ELSE f."Name" END AS "Name") n
                CROSS JOIN LATERAL (SELECT GREATEST(
                    word_similarity({q}, n."Name"), word_similarity({q}, COALESCE(f."NameBg", ''))
                ) AS value OFFSET 0) score
                WHERE (f."OwnerUserId" IS NULL OR f."OwnerUserId" = {userId})
                  AND (f."Name" %> {q} OR f."NameBg" %> {q})
                  AND score.value >= {minScore}
                ORDER BY "Own" DESC, "Score" DESC, length(n."Name"), f."Id"
                LIMIT {take}
                """).ToListAsync(ct),

            (true, true) => db.Database.SqlQuery<FoodMatch>($"""
                SELECT f."Id", n."Name", f."NameBg", f."Brand", f."KcalPer100g", f."ProteinPer100g", f."CarbsPer100g", f."FatPer100g",
                       f."FiberPer100g", f."SaturatedFatPer100g", f."DefaultServingGrams", f."OwnerUserId" IS NOT NULL AS "Own",
                       (f."Source" = 'Manual' AND f."OwnerUserId" IS NULL AND f."AddedByUserId" IS NOT NULL AND f."AddedByUserId" <> {userId}) AS "ByOther",
                       score.value::float8 AS "Score",
                       f."PieceGrams", f."PackGrams", f."ValuesEstimated", f."Unit" = 'Millilitres' AS "PerMillilitre", f."Source", f."Category", NULLIF(f."Name", n."Name") AS "Translation"
                FROM "FoodItems" f
                CROSS JOIN LATERAL (SELECT CASE WHEN f."Source" = 'OpenFoodFacts' THEN COALESCE(f."NameBg", f."Name") ELSE f."Name" END AS "Name") n
                CROSS JOIN LATERAL (SELECT GREATEST(
                    word_similarity({q}, n."Name"), word_similarity({q}, COALESCE(f."NameBg", '')),
                    CASE WHEN word_similarity(f."Brand", {q}) = 1 THEN GREATEST(
                        word_similarity({q}, f."Brand" || ' ' || n."Name"), word_similarity({q}, n."Name" || ' ' || f."Brand"),
                        word_similarity({q}, f."Brand" || ' ' || f."NameBg"), word_similarity({q}, f."NameBg" || ' ' || f."Brand")) END
                ) AS value OFFSET 0) score
                WHERE (f."OwnerUserId" IS NULL OR f."OwnerUserId" = {userId})
                  AND (f."Name" %> {q} OR f."NameBg" %> {q} OR f."Brand" %> ANY ({brandTokens}))
                  AND score.value >= {minScore}
                ORDER BY "Own" DESC, "Score" DESC, length(n."Name"), f."Id"
                LIMIT {take}
                """).ToListAsync(ct),

            _ => db.Database.SqlQuery<FoodMatch>($"""
                SELECT f."Id", n."Name", f."NameBg", f."Brand", f."KcalPer100g", f."ProteinPer100g", f."CarbsPer100g", f."FatPer100g",
                       f."FiberPer100g", f."SaturatedFatPer100g", f."DefaultServingGrams", f."OwnerUserId" IS NOT NULL AS "Own",
                       (f."Source" = 'Manual' AND f."OwnerUserId" IS NULL AND f."AddedByUserId" IS NOT NULL AND f."AddedByUserId" <> {userId}) AS "ByOther",
                       score.value::float8 AS "Score",
                       f."PieceGrams", f."PackGrams", f."ValuesEstimated", f."Unit" = 'Millilitres' AS "PerMillilitre", f."Source", f."Category", NULLIF(f."Name", n."Name") AS "Translation"
                FROM "FoodItems" f
                CROSS JOIN LATERAL (SELECT CASE WHEN f."Source" = 'OpenFoodFacts' THEN COALESCE(f."NameBg", f."Name") ELSE f."Name" END AS "Name") n
                CROSS JOIN LATERAL (SELECT GREATEST(
                    word_similarity({q}, n."Name"), word_similarity({q}, COALESCE(f."NameBg", '')),
                    CASE WHEN {includeBrand} AND word_similarity(f."Brand", {q}) = 1 THEN GREATEST(
                        word_similarity({q}, f."Brand" || ' ' || n."Name"), word_similarity({q}, n."Name" || ' ' || f."Brand"),
                        word_similarity({q}, f."Brand" || ' ' || f."NameBg"), word_similarity({q}, f."NameBg" || ' ' || f."Brand")) END
                ) AS value OFFSET 0) score
                WHERE (f."OwnerUserId" IS NULL OR f."OwnerUserId" = {userId})
                  AND score.value >= {minScore}
                ORDER BY "Own" DESC, "Score" DESC, length(n."Name"), f."Id"
                LIMIT {take}
                """).ToListAsync(ct),
        }, ct);
        if (searchScopeCache is not null)
        {
            searchScopeCache[cacheKey] = results;
            return [.. results];
        }

        return results;
    }

    /// <summary>
    /// The shared USDA and reference foods with exactly these names (<see cref="EverydayFoods"/>); names this install
    /// doesn't have are left out. A name stored twice gives its first row.
    /// </summary>
    internal async Task<IReadOnlyDictionary<SharedFoodName, FoodMatch>> SharedByNameAsync(IEnumerable<SharedFoodName> names, CancellationToken ct)
    {
        var wanted = names.ToLookup(n => n.Source, n => n.Name);
        if (wanted.Count == 0)
        {
            return new Dictionary<SharedFoodName, FoodMatch>();
        }

        var usda = wanted[FoodSource.Usda].Distinct().ToArray();
        var reference = wanted[FoodSource.Reference].Distinct().ToArray();
        var rows = await CatalogueAsync(ct) is { } catalogue ? catalogue.SharedByName(usda, reference) : await db.Database.SqlQuery<FoodMatch>($"""
            SELECT f."Id", f."Name", f."NameBg", f."Brand", f."KcalPer100g", f."ProteinPer100g", f."CarbsPer100g", f."FatPer100g",
                   f."FiberPer100g", f."SaturatedFatPer100g", f."DefaultServingGrams", FALSE AS "Own", FALSE AS "ByOther", 1::float8 AS "Score",
                   f."PieceGrams", f."PackGrams", f."ValuesEstimated", f."Unit" = 'Millilitres' AS "PerMillilitre", f."Source", f."Category", NULL::text AS "Translation"
            FROM "FoodItems" f
            WHERE f."OwnerUserId" IS NULL
              AND ((f."Source" = 'Usda' AND f."Name" = ANY ({usda})) OR (f."Source" = 'Reference' AND f."NameBg" = ANY ({reference})))
            ORDER BY f."Id"
            """).ToListAsync(ct);
        return rows
            .GroupBy(f => f.Source == nameof(FoodSource.Usda) ? new SharedFoodName(FoodSource.Usda, f.Name) : new SharedFoodName(FoodSource.Reference, f.NameBg!))
            .ToDictionary(g => g.Key, g => g.First());
    }

    /// <summary>Those of these foods that count in ml (SPEC 4).</summary>
    public async Task<IReadOnlySet<int>> MillilitreFoodsAsync(IEnumerable<int> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return list.Count == 0 ? new HashSet<int>()
            : (await db.FoodItems.Where(f => list.Contains(f.Id) && f.Unit == FoodUnit.Millilitres).Select(f => f.Id).ToListAsync(ct)).ToHashSet();
    }

    /// <summary>What Check foods shows about these foods: unit, source, whether they are the account's own, and their weights.</summary>
    public async Task<IReadOnlyDictionary<int, ReviewFood>> ReviewFoodsAsync(IEnumerable<int> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        if (list.Count == 0)
        {
            return new Dictionary<int, ReviewFood>();
        }

        var rows = await db.FoodItems.AsNoTracking().Where(f => list.Contains(f.Id))
            .Select(f => new { f.Id, f.Unit, f.Source, Own = f.OwnerUserId != null, f.PieceGrams, f.PackGrams, f.DefaultServingGrams })
            .ToListAsync(ct);
        return rows.ToDictionary(f => f.Id, f => new ReviewFood(f.Unit, f.Source, f.Own, new UnitWeights(f.PieceGrams, f.PackGrams, f.DefaultServingGrams)));
    }

    /// <summary>Those of these foods that are the account's recipes (SPEC 5.12).</summary>
    public async Task<HashSet<int>> RecipeIdsAsync(IEnumerable<int> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return list.Count == 0 ? [] : (await db.FoodItems.Where(f => list.Contains(f.Id) && f.Source == FoodSource.Recipe).Select(f => f.Id).ToListAsync(ct)).ToHashSet();
    }

    /// <summary>The food when this user may see it (their own or a shared one), otherwise null.</summary>
    public Task<FoodItem?> FindVisibleAsync(int id, CancellationToken ct) =>
        db.FoodItems.SingleOrDefaultAsync(f => f.Id == id, ct);

    /// <summary>
    /// A shared manual food another account added, deleted accounts included (SPEC 7). Says nothing about who; an
    /// unknown creator (older foods nobody logged) claims nothing.
    /// </summary>
    public static bool AddedByAnother(FoodItem item, string? userId) =>
        item.Source == FoodSource.Manual && item.OwnerUserId is null && item.AddedByUserId is { } addedBy && addedBy != userId;

    /// <summary>
    /// The Search tab's ranking (SPEC 7 Food): the user's own foods first, then names that start with what was typed
    /// (which also catches plurals: "banana" starts "Bananas, raw"), then the closest by similarity, shorter names
    /// first. A bare everyday word starts with the plain food it means (<see cref="EverydayFoods"/>), raw and cooked. The
    /// same food from two sources is listed once, and half the places are for shop products when that many match. The matcher keeps its own ranking (<see cref="SearchAsync"/>).
    /// </summary>
    /// <param name="category">Only foods of this category (SPEC 6.8). With it the search can be empty, to look through the category.</param>
    public async Task<List<FoodMatch>> SearchForPickerAsync(string query, int take, CancellationToken ct, bool excludeRecipes = false, FoodCategory? category = null, bool mostProtein = false)
    {
        var q = query.Trim();
        if (q.Length < 2 && category is null)
        {
            return [];
        }

        if (mostProtein)
        {
            return await MostProteinAsync(q, take, excludeRecipes, category, ct);
        }

        var found = q.Length < 2 ? await InCategoryAsync(category!.Value, take, excludeRecipes, ct) : await PickAsync(q, take, excludeRecipes, category, ct);
        // Bulgarian typed in Latin letters ("boza") meets no Cyrillic-only product name, only look-alikes ("Borage, raw").
        // When no result has every word typed, its Cyrillic reading is searched too (QA 2026-11-24 M4), and its results
        // go first if one of their names starts with it. A search that finds its words ("chicken breast") is left alone.
        var everyday = EverydayFoods.Find(q);
        if (q.Length >= 2 && !found.Any(f => HasWords(f, q)) && Plate.Core.Text.BulgarianLatin.ToCyrillic(q) is { } reading)
        {
            everyday ??= EverydayFoods.Find(reading);
            var read = await PickAsync(reading, take, excludeRecipes, category, ct);
            found = (read.Any(f => StartsWith(f, reading)) ? read.Concat(found) : found.Concat(read)).DistinctBy(f => f.Id).ToList();
        }

        List<FoodMatch> plain = everyday is null ? [] : await PlainFoodsAsync(everyday, category, ct);
        if (plain.Count > 0)
        {
            found = [.. found.Where(f => f.Own), .. plain, .. found.Where(f => !f.Own)];
            found = found.DistinctBy(f => f.Id).ToList();
        }

        // The reference tables repeat some USDA foods under the same name with slightly different numbers ("Bananas,
        // raw" three times); one is shown, the earliest stored, which is USDA's (seeded first). Own foods are kept. Of
        // products with one package name and brand, the best match is shown.
        var keep = found
            .GroupBy(SameFood)
            .Select(g => (g.FirstOrDefault(f => IsProduct(f) || plain.Any(p => p.Id == f.Id)) ?? g.MinBy(f => f.Id)!).Id)
            .ToHashSet();
        var listed = found.Where(f => keep.Contains(f.Id)).Take(take).ToList();
        return q.Length < 2 || listed.Count < take ? listed : await WithProductsAsync(listed, q, excludeRecipes, category, ct);
    }

    /// <summary>
    /// The matches with the most protein per calorie, the user's own first. All of them are compared, not only the best
    /// named ones, but only those with every word typed: a look-alike with more protein would come first otherwise.
    /// </summary>
    private async Task<List<FoodMatch>> MostProteinAsync(string q, int take, bool excludeRecipes, FoodCategory? category, CancellationToken ct)
    {
        List<FoodMatch> found;
        if (q.Length < 2)
        {
            found = await InCategoryAsync(category!.Value, take, excludeRecipes, ct, mostProtein: true);
        }
        else
        {
            var everyday = EverydayFoods.Find(q);
            found = (await PickAsync(q, ProductPool, excludeRecipes, category, ct)).Where(f => HasWords(f, q)).ToList();
            if (found.Count == 0 && Plate.Core.Text.BulgarianLatin.ToCyrillic(q) is { } reading)
            {
                everyday ??= EverydayFoods.Find(reading);
                found = (await PickAsync(reading, ProductPool, excludeRecipes, category, ct)).Where(f => HasWords(f, reading)).ToList();
            }

            if (everyday is not null)
            {
                found = found.Concat(await PlainFoodsAsync(everyday, category, ct)).DistinctBy(f => f.Id).ToList();
            }
        }

        return found
            .GroupBy(SameFood)
            .Select(g => g.FirstOrDefault(IsProduct) ?? g.MinBy(f => f.Id)!)
            .OrderByDescending(f => f.Own)
            .ThenByDescending(f => FoodMath.ProteinPer100Kcal(f.Per100))
            .ThenByDescending(f => f.Score).ThenBy(f => f.Id)
            .Take(take).ToList();
    }

    /// <summary>Foods with the same key are one to the user; a product goes by the name on its package.</summary>
    private static (bool Own, string Name, string? Brand) SameFood(FoodMatch f) =>
        (f.Own, (IsProduct(f) ? f.NameBg ?? f.Name : f.Name).ToLowerInvariant(), f.Brand?.ToLowerInvariant());

    /// <summary>One maker's food: a product from Open Food Facts, or a food of the private file that has a brand.</summary>
    internal static bool IsProduct(FoodMatch f) => IsProduct(f.Source, f.Brand);

    internal static bool IsProduct(string? source, string? brand) =>
        source == nameof(FoodSource.OpenFoodFacts) || source == nameof(FoodSource.Reference) && !string.IsNullOrEmpty(brand);

    /// <summary>
    /// A full list with half its places for shop products, when that many match every word: USDA has enough kinds of
    /// "cheese" and "rice" to fill it. They take the last places of the generic foods; the first ones stay as ranked.
    /// Products that are the food itself go before those that only name it ("Milk chocolate" for "milk").
    /// </summary>
    private async Task<List<FoodMatch>> WithProductsAsync(List<FoodMatch> listed, string q, bool excludeRecipes, FoodCategory? category, CancellationToken ct)
    {
        var missing = listed.Count / 2 - listed.Count(IsProduct);
        if (missing <= 0)
        {
            return listed;
        }

        var known = listed.Select(SameFood).ToHashSet();
        var products = (await PickAsync(q, ProductPool, excludeRecipes, category, ct, productsOnly: true))
            .OrderByDescending(f => IsTheFood(f.Name, q))
            .Where(f => NamesEveryWord(f, q) && known.Add(SameFood(f)))
            .Take(missing).ToList();
        var dropped = listed.Where(f => !f.Own && !IsProduct(f)).TakeLast(products.Count).Select(f => f.Id).ToHashSet();
        return [.. listed.Where(f => !dropped.Contains(f.Id)), .. products.Take(dropped.Count)];
    }

    // Enough to reach "Fresh milk" behind every product whose name starts with "Milk".
    private const int ProductPool = 400;

    private static readonly HashSet<string> TailWords = ["with", "without", "in", "from", "for", "of", "and", "no"];

    /// <summary>
    /// The English name ends with the search, apart from numbers and what follows a comma or a word like "with":
    /// "Fresh milk 3%" is milk and "Milk chocolate" isn't. English puts the food last; the ranking looks at the start.
    /// </summary>
    internal static bool IsTheFood(string name, string query)
    {
        var wanted = SearchWords(query).Select(WordForms).ToList();
        var words = SearchWords(name.Split(',', '(')[0])
            .TakeWhile((w, i) => i == 0 || !TailWords.Contains(w))
            .Where(w => !char.IsDigit(w[0])).TakeLast(wanted.Count).Select(WordForms).ToList();
        return wanted.Count > 0 && words.Count == wanted.Count && words.Zip(wanted, (a, b) => a.Any(b.Contains)).All(same => same);
    }

    /// <summary>Every word of the search is a word of the food's English name or of its Bulgarian one, in any number or ending.</summary>
    private static bool NamesEveryWord(FoodMatch f, string query)
    {
        var wanted = SearchWords(query).Select(WordForms).ToList();
        return new[] { f.Name, f.NameBg }.OfType<string>().Any(name =>
        {
            var words = SearchWords(name).SelectMany(WordForms).ToHashSet();
            return wanted.All(forms => forms.Any(words.Contains));
        });
    }

    /// <summary>A word's forms in the matcher, and an English plural's singular ones ("eggs", "berries", "tomatoes").</summary>
    private static IEnumerable<string> WordForms(string word)
    {
        var forms = FoodMatcher.Forms(word);
        if (word.Length <= 3 || !word.EndsWith('s') || word.EndsWith("ss", StringComparison.Ordinal)) return forms;
        forms = forms.Append(word[..^1]);
        return word.EndsWith("es", StringComparison.Ordinal) ? forms.Append(word[..^2]) : forms;
    }

    /// <summary>The foods an everyday word means, as sold and then cooked: "spaghetti" is plain pasta, which no name says.</summary>
    private async Task<List<FoodMatch>> PlainFoodsAsync(EverydayFood everyday, FoodCategory? category, CancellationToken ct)
    {
        var stored = await SharedByNameAsync(everyday.Foods, ct);
        FoodMatch? Stored(SharedFoodName? name) => name is { } n ? stored.GetValueOrDefault(n) : null;
        return new[] { Stored(everyday.Food) ?? Stored(everyday.Fallback), Stored(everyday.Cooked) }
            .OfType<FoodMatch>()
            .Where(f => category is null || f.Category == category.ToString())
            .ToList();
    }

    /// <summary>Matches a food whose English or Bulgarian name starts with the search.</summary>
    private static bool StartsWith(FoodMatch f, string query) =>
        f.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase) || f.NameBg?.StartsWith(query, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Every word of the search starts a word of the food's name in either language.</summary>
    private static bool HasWords(FoodMatch f, string query)
    {
        var names = SearchWords(f.Name + " " + f.NameBg);
        return SearchWords(query).All(w => names.Any(n => n.StartsWith(w, StringComparison.Ordinal)));
    }

    internal static string[] SearchWords(string text) =>
        text.ToLowerInvariant().Split(text.Where(c => !char.IsLetterOrDigit(c)).Distinct().ToArray(), StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// The plain food's name for a search, in the forms its last word may take: a USDA or reference name's part before
    /// the first comma is the food itself ("Bananas" in "Bananas, raw", "Кафе" in "Кафе, варено / филтърно"), and in
    /// Bulgarian it may be the plural or another ending ("Мандарини" for "мандарина", QA 2026-11-24 M5).
    /// </summary>
    internal static string[] HeadForms(string query)
    {
        var words = query.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return [];
        var last = words[^1];
        var prefix = string.Join(' ', words[..^1]);
        var forms = new HashSet<string> { last };
        if (last.Any(c => c is >= 'а' and <= 'я'))
        {
            foreach (var stem in FoodMatcher.Forms(last).Append(FoodMatcher.Stem(last)))
                foreach (var ending in new[] { "", "и", "а", "о", "е", "я", "ове", "еве", "ът", "ят", "та", "то", "те", "ета" })
                    forms.Add(stem + ending);
        }
        else
        {
            forms.UnionWith([last + "s", last + "es"]);
            if (last.Length > 3 && last.EndsWith('y')) forms.Add(last[..^1] + "ies");
        }

        return forms.Select(f => prefix.Length == 0 ? f : prefix + " " + f).ToArray();
    }

    /// <summary>The first foods of a category: the user's own, then the plain ones before those of a brand, the shortest names (as shown) first.</summary>
    private Task<List<FoodMatch>> InCategoryAsync(FoodCategory category, int take, bool excludeRecipes, CancellationToken ct, bool mostProtein = false)
    {
        var userId = currentUser.UserId ?? "";
        var bulgarian = Localization.Localizer.IsBulgarian;
        var foods = db.FoodItems.Where(f => f.Category == category && (!excludeRecipes || f.Source != FoodSource.Recipe));
        // The same order as FoodMath.ProteinPer100Kcal.
        var ordered = mostProtein
            ? foods.OrderByDescending(f => f.OwnerUserId != null)
                .ThenByDescending(f => f.KcalPer100g > 0 && f.ProteinPer100g >= FoodMath.MinProteinToRank ? f.ProteinPer100g / f.KcalPer100g : 0).ThenBy(f => f.Id)
            : foods.OrderByDescending(f => f.OwnerUserId != null).ThenBy(f => f.Brand != null).ThenBy(f => (bulgarian ? f.NameBg ?? f.Name : f.Name).Length).ThenBy(f => f.Id);
        return ordered
            .Take(take * 2)
            .Select(f => new FoodMatch(f.Id, f.Name, f.NameBg, f.Brand, f.KcalPer100g, f.ProteinPer100g, f.CarbsPer100g, f.FatPer100g, f.FiberPer100g,
                f.SaturatedFatPer100g, f.DefaultServingGrams, f.OwnerUserId != null,
                f.Source == FoodSource.Manual && f.OwnerUserId == null && f.AddedByUserId != null && f.AddedByUserId != userId,
                0, f.PieceGrams, f.PackGrams, f.ValuesEstimated, f.Unit == FoodUnit.Millilitres, f.Source.ToString(), category.ToString(), null))
            .ToListAsync(ct);
    }

    private async Task<List<FoodMatch>> PickAsync(string q, int take, bool excludeRecipes, FoodCategory? category, CancellationToken ct, bool productsOnly = false)
    {
        var userId = currentUser.UserId ?? "";
        var inCategory = category?.ToString() ?? "";
        var lower = q.ToLowerInvariant();
        var heads = HeadForms(q);
        // A one-word search also ranks names whose first word is one of its forms ("Мандарина без семки") above names
        // that only contain it ("Сок от портокал и мандарина").
        var firsts = q.Trim().Contains(' ') ? [] : heads;
        if (await CatalogueAsync(ct) is { } catalogue) return catalogue.Pick(q, take * 2, excludeRecipes, inCategory, heads, firsts, userId, productsOnly);
        return await WithWordSimilarityAsync(0.3, _ => db.Database.SqlQuery<FoodMatch>($"""
            WITH m AS (
                SELECT f."Id", f."Name", f."NameBg", f."Brand", f."KcalPer100g", f."ProteinPer100g", f."CarbsPer100g", f."FatPer100g",
                       f."FiberPer100g", f."SaturatedFatPer100g", f."DefaultServingGrams", f."OwnerUserId" IS NOT NULL AS "Own",
                       (f."Source" = 'Manual' AND f."OwnerUserId" IS NULL AND f."AddedByUserId" IS NOT NULL AND f."AddedByUserId" <> {userId}) AS "ByOther",
                       f."PieceGrams", f."PackGrams", f."ValuesEstimated", f."Unit" = 'Millilitres' AS "PerMillilitre", f."Source", f."Category",
                       GREATEST(word_similarity({q}, f."Name"), word_similarity({q}, COALESCE(f."NameBg", ''))) AS sim,
                       starts_with(lower(f."Name"), {lower}) OR starts_with(lower(COALESCE(f."NameBg", '')), {lower}) AS pre,
                       starts_with(lower(COALESCE(f."NameBg", '')), {lower}) AND NOT starts_with(lower(f."Name"), {lower}) AS pre_bg,
                       lower(btrim(split_part(f."Name", ',', 1))) = ANY({heads}) OR lower(btrim(split_part(COALESCE(f."NameBg", ''), ',', 1))) = ANY({heads}) AS head,
                       lower(split_part(btrim(regexp_replace(f."Name", '[,(/]', ' ', 'g')), ' ', 1)) = ANY({firsts})
                           OR lower(split_part(btrim(regexp_replace(COALESCE(f."NameBg", ''), '[,(/]', ' ', 'g')), ' ', 1)) = ANY({firsts}) AS first,
                       f."Source" = 'OpenFoodFacts' OR (f."Source" = 'Reference' AND COALESCE(f."Brand", '') <> '') AS product
                FROM "FoodItems" f
                WHERE (f."OwnerUserId" IS NULL OR f."OwnerUserId" = {userId})
                  AND (NOT {excludeRecipes} OR f."Source" <> 'Recipe')
                  AND (NOT {productsOnly} OR f."Source" = 'OpenFoodFacts' OR (f."Source" = 'Reference' AND COALESCE(f."Brand", '') <> ''))
                  AND ({inCategory} = '' OR f."Category" = {inCategory})
                  AND (f."Name" %> {q} OR f."NameBg" %> {q})
                  AND GREATEST(word_similarity({q}, f."Name"), word_similarity({q}, COALESCE(f."NameBg", ''))) >= 0.3
            )
            SELECT "Id", "Name", "NameBg", "Brand", "KcalPer100g", "ProteinPer100g", "CarbsPer100g", "FatPer100g",
                   "FiberPer100g", "SaturatedFatPer100g", "DefaultServingGrams", "Own", "ByOther", (sim + CASE WHEN pre THEN 1 ELSE 0 END)::float8 AS "Score",
                   "PieceGrams", "PackGrams", "ValuesEstimated", "PerMillilitre", "Source", "Category", NULL::text AS "Translation"
            FROM m
            -- The plain food first: its name before the comma is the search ("Bananas, raw", "Банани, сурови" for
            -- "банан"), above products that only start with it ("Банан нектар") or names that only contain it. Then names
            -- whose first word is the search, then names that start with it, the shortest first in the search's language
            -- ("Bananas, raw" before "Bananas, dehydrated, or banana powder", "Кафе еспресо" before "Кафе ликьор, 26.5%");
            -- the rest by similarity.
            -- Among those named exactly the search, a maker's ("Rice") goes after the plain ones ("Rice, white, ...").
            ORDER BY "Own" DESC, head DESC, head AND product, first DESC, pre DESC, CASE WHEN pre_bg THEN length("NameBg") WHEN pre THEN length("Name") END, sim DESC, length("Name"), "Id"
            LIMIT {take * 2}
            """).ToListAsync(ct), ct);
    }

    private async Task<List<FoodMatch>> WithWordSimilarityAsync(double minScore, Func<bool, Task<List<FoodMatch>>> read, CancellationToken ct)
    {
        // A zero/non-finite threshold needs the original unfiltered candidate set (including score zero).
        if (minScore <= 0 || minScore > 1 || !double.IsFinite(minScore)) return await read(false);

        // pg_trgm's operator threshold is float4. Use a slightly looser indexed predicate, then keep the
        // original float8 >= comparison above, including exact boundary matches. Also set random_page_cost
        // for cached/SSD storage so Postgres picks the GIN Bitmap Index Scan over a ~200 ms Seq Scan on
        // common foods (word_similarity has procost=1, so the default random_page_cost=4 underprices Seq Scan).
        // SET LOCAL cannot leak into a pooled connection or alter another search's settings.
        var threshold = MathF.Max(0, MathF.BitDecrement((float)minScore)).ToString("R", CultureInfo.InvariantCulture);
        if (inSearchScope)
        {
            if (activeThreshold != threshold)
            {
                await db.Database.ExecuteSqlAsync($"SELECT set_config('pg_trgm.word_similarity_threshold', {threshold}, true), set_config('random_page_cost', '1.1', true)", ct);
                activeThreshold = threshold;
            }

            return await read(true);
        }

        var existing = db.Database.CurrentTransaction;
        await using var owned = existing is null ? await db.Database.BeginTransactionAsync(ct) : null;
        if (existing is not null) await existing.CreateSavepointAsync("FoodSearchThreshold", ct);
        try
        {
            await db.Database.ExecuteSqlAsync($"SELECT set_config('pg_trgm.word_similarity_threshold', {threshold}, true), set_config('random_page_cost', '1.1', true)", ct);
            return await read(true);
        }
        finally
        {
            if (existing is not null)
            {
                // This scope only reads. Rolling back its savepoint also restores the caller's setting,
                // even when a cancelled/failed query left the transaction in an error state.
                await existing.RollbackToSavepointAsync("FoodSearchThreshold", CancellationToken.None);
                await existing.ReleaseSavepointAsync("FoodSearchThreshold", CancellationToken.None);
            }
        }
    }

    public async Task<FoodItem> GetAsync(int id, CancellationToken ct) =>
        await db.FoodItems.SingleOrDefaultAsync(f => f.Id == id, ct) ?? throw new NotFoundException("Food not found.");

    /// <summary>The user's own food with this barcode, else a shared one. Never asks Open Food Facts.</summary>
    public async Task<FoodItem?> FindByBarcodeAsync(string barcode, CancellationToken ct) =>
        // The query filter hides other users' private foods (SPEC 4).
        await db.FoodItems.Where(f => f.Barcode == barcode).OrderBy(f => f.OwnerUserId == null).FirstOrDefaultAsync(ct);

    /// <summary>The cached food for a barcode, else an Open Food Facts lookup that is cached as a shared food.</summary>
    public async Task<BarcodeResult> LookupBarcodeAsync(string barcode, CancellationToken ct)
    {
        if (!Barcodes.IsValid(barcode))
        {
            throw new ValidationException("That isn't a valid EAN or UPC barcode.");
        }

        // The user's own food first, then a shared one (SPEC 4).
        var cached = await FindByBarcodeAsync(barcode, ct);
        if (cached is not null)
        {
            return UnusableBarcodeFood(cached)
                ? new BarcodeResult(LookupStatus.NoNutrition, null)
                : new BarcodeResult(LookupStatus.Found, cached);
        }

        var lookup = await foodDatabase.GetByBarcodeAsync(barcode, ct);
        if (lookup.Product is not { } p)
        {
            return new BarcodeResult(lookup.Status, null);
        }

        if (FoodMath.Validate(100, p.Per100) is not null)
        {
            return new BarcodeResult(LookupStatus.NoNutrition, null);
        }

        return new BarcodeResult(LookupStatus.Found, await CacheAsync(p, ct));
    }

    /// <summary>
    /// Names a shared product Open Food Facts had no name for. Only the first name counts: the update is conditional,
    /// so a second user (or a stale page) leaves it as it is. The user's own entries still carrying the stand-in name
    /// get the new one.
    /// </summary>
    public async Task<FoodItem> NameUnnamedAsync(FoodItem item, string name, CancellationToken ct)
    {
        name = string.Join(' ', name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (!item.Unnamed || name.Length == 0)
        {
            return item;
        }

        // Short enough that the entry's "name (brand)" stays within its 200 characters.
        name = name.Length > MaxGivenName ? name[..MaxGivenName] : name;
        var named = await db.FoodItems.Where(f => f.Id == item.Id && f.Unnamed)
            .ExecuteUpdateAsync(s => s.SetProperty(f => f.Name, name).SetProperty(f => f.Unnamed, false), ct);
        if (named == 1)
        {
            var old = EntryDescription(item.Name, item.Brand);
            await db.FoodLog.Where(e => e.FoodItemId == item.Id && e.Description == old)
                .ExecuteUpdateAsync(s => s.SetProperty(e => e.Description, Clip(EntryDescription(name, item.Brand))), ct);
        }

        await db.Entry(item).ReloadAsync(ct);
        return item;
    }

    public const int MaxGivenName = 100;

    /// <summary>How a logged packaged food is described: its name, then the brand in brackets unless the name starts with it.</summary>
    public static string EntryDescription(string name, string? brand) =>
        brand is null || name.StartsWith(brand, StringComparison.OrdinalIgnoreCase) ? name : $"{name} ({brand})";

    public Task<ProductSearch> SearchOpenFoodFactsAsync(string query, CancellationToken ct) =>
        query.Trim().Length < 2 ? Task.FromResult(new ProductSearch(LookupStatus.NotFound, [])) : foodDatabase.SearchAsync(query.Trim(), ct);

    public static bool UnusableBarcodeFood(FoodItem food) =>
        food.Source == FoodSource.OpenFoodFacts && FoodMath.Validate(100, food.Per100()) is not null;

    /// <summary>Stores an Open Food Facts product as a shared food so repeat scans need no API call.</summary>
    public async Task<FoodItem> CacheAsync(ProductInfo p, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(p.Barcode) && await db.FoodItems.IgnoreQueryFilters().SingleOrDefaultAsync(f => f.Barcode == p.Barcode && f.OwnerUserId == null, ct) is { } existing)
        {
            return existing;
        }

        var item = new FoodItem
        {
            Name = Clip(p.Name),
            NameBg = p.NameBg is null ? null : Clip(p.NameBg),
            Brand = p.Brand is null ? null : Clip(p.Brand),
            Barcode = Barcodes.IsValid(p.Barcode) ? p.Barcode : null,
            KcalPer100g = p.Per100.Kcal,
            ProteinPer100g = p.Per100.Protein,
            CarbsPer100g = p.Per100.Carbs,
            FatPer100g = p.Per100.Fat,
            FiberPer100g = p.Per100.Fiber,
            SaturatedFatPer100g = p.Per100.SaturatedFat,
            DefaultServingGrams = p.ServingGrams,
            PieceGrams = p.PieceGrams,
            PackGrams = p.PackGrams,
            Source = FoodSource.OpenFoodFacts,
            Category = p.Category,
            Unnamed = p.Unnamed,
        };
        db.FoodItems.Add(item);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation())
        {
            // Another scan of the same product stored it after the check above.
            db.Entry(item).State = EntityState.Detached;
            return await db.FoodItems.IgnoreQueryFilters().SingleAsync(f => f.Barcode == item.Barcode && f.OwnerUserId == null, ct);
        }

        return item;
    }

    /// <summary>
    /// Asks Open Food Facts for the category of every scanned product stored without one, such as those from before the
    /// column (SPEC 6.8), and changes nothing else about them. Stops when it is told to slow down; run again, it goes on with
    /// the rest.
    /// </summary>
    public async Task<CategoryFill> FillCategoriesAsync(TimeSpan pause, CancellationToken ct)
    {
        var items = await db.FoodItems.IgnoreQueryFilters()
            .Where(f => f.Source == FoodSource.OpenFoodFacts && f.OwnerUserId == null && f.Category == null && f.Barcode != null)
            .OrderBy(f => f.Id).ToListAsync(ct);
        var (asked, filled) = (0, 0);
        foreach (var item in items)
        {
            if (asked > 0)
            {
                await Task.Delay(pause, ct);
            }

            var lookup = await foodDatabase.GetByBarcodeAsync(item.Barcode!, ct);
            if (lookup.Status == LookupStatus.RateLimited)
            {
                return new CategoryFill(items.Count, asked, filled, RateLimited: true);
            }

            asked++;
            if (lookup.Product?.Category is { } category)
            {
                item.Category = category;
                await db.SaveChangesAsync(ct);
                filled++;
            }
        }

        return new CategoryFill(items.Count, asked, filled, RateLimited: false);
    }

    /// <summary>
    /// Re-fetches a shared Open Food Facts product by barcode and updates its cached names, brand and nutrition in place
    /// (past log entries keep their snapshots). Refuses non-OFF shared items so manual label entries are never overwritten.
    /// </summary>
    public async Task<BarcodeRefreshResult> RefreshOpenFoodFactsAsync(string rawCode, CancellationToken ct)
    {
        var barcode = Barcodes.Normalize(rawCode);
        if (!Barcodes.IsValid(barcode))
        {
            throw new ValidationException("That isn't a valid EAN or UPC barcode.");
        }

        var existing = await db.FoodItems.IgnoreQueryFilters()
            .SingleOrDefaultAsync(f => f.Barcode == barcode && f.OwnerUserId == null, ct);
        if (existing is not null && existing.Source != FoodSource.OpenFoodFacts)
        {
            throw new ValidationException($"Barcode {barcode} is a {existing.Source} item, not an Open Food Facts cache row.");
        }

        var lookup = await foodDatabase.GetByBarcodeAsync(barcode, ct);
        if (lookup.Product is not { } p)
        {
            return new BarcodeRefreshResult(lookup.Status, existing, existing?.Name, existing?.NameBg, false);
        }

        if (FoodMath.Validate(100, p.Per100) is not null)
        {
            return new BarcodeRefreshResult(LookupStatus.NoNutrition, existing, existing?.Name, existing?.NameBg, false);
        }

        if (existing is null)
        {
            var created = await CacheAsync(p, ct);
            return new BarcodeRefreshResult(LookupStatus.Found, created, null, null, true);
        }

        var oldName = existing.Name;
        var oldNameBg = existing.NameBg;
        // A name someone gave the product stands while Open Food Facts still has none.
        if (!p.Unnamed || existing.Unnamed)
        {
            var (name, nameBg) = (Clip(p.Name), p.NameBg is null ? null : Clip(p.NameBg));
            // The seed's English name (SPEC 6.3) stands while Open Food Facts has only the same Bulgarian one.
            if (name != nameBg || existing.NameBg != nameBg)
            {
                existing.Name = name;
            }

            existing.NameBg = nameBg;
            existing.Unnamed = p.Unnamed;
        }

        existing.Brand = p.Brand is null ? null : Clip(p.Brand);
        existing.KcalPer100g = p.Per100.Kcal;
        existing.ProteinPer100g = p.Per100.Protein;
        existing.CarbsPer100g = p.Per100.Carbs;
        existing.FatPer100g = p.Per100.Fat;
        existing.FiberPer100g = p.Per100.Fiber;
        existing.SaturatedFatPer100g = p.Per100.SaturatedFat;
        existing.DefaultServingGrams = p.ServingGrams;
        existing.PieceGrams = p.PieceGrams;
        existing.PackGrams = p.PackGrams;
        existing.Category ??= p.Category; // the seed's was checked by hand
        await db.SaveChangesAsync(ct);
        return new BarcodeRefreshResult(LookupStatus.Found, existing, oldName, oldNameBg, true);
    }

    /// <summary>
    /// A food typed in by hand. With a barcode and <paramref name="share"/> it is shared, so others who scan the same
    /// product get it; otherwise it belongs to this user only (SPEC 4).
    /// </summary>
    public async Task<FoodItem> CreateManualAsync(string? name, string? barcode, Per100g per100, decimal? servingGrams, bool share, CancellationToken ct,
        FoodUnit unit = FoodUnit.Grams, FoodCategory? category = null)
    {
        (name, barcode) = CheckManual(name, barcode, per100, servingGrams, unit, category);
        var userId = currentUser.UserId ?? throw new InvalidOperationException("No signed-in user.");
        var shared = barcode is not null && share;
        var taken = new ValidationException(shared
            ? "A food with that barcode is already shared. Scan it again to use it."
            : "You already have a food with that barcode.");
        var existing = barcode is null ? null : await db.FoodItems.IgnoreQueryFilters().SingleOrDefaultAsync(
            f => f.Barcode == barcode && (shared ? f.OwnerUserId == null : f.OwnerUserId == userId), ct);
        if (existing is not null)
        {
            if (!shared || !UnusableBarcodeFood(existing)) throw taken;

            // Release the code for the corrected product. Older log entries keep their linked food and stored totals.
            await db.FoodItems.Where(f => f.Id == existing.Id && f.Barcode == barcode && f.Source == FoodSource.OpenFoodFacts)
                .ExecuteUpdateAsync(s => s.SetProperty(f => f.Barcode, (string?)null), ct);
        }

        var item = new FoodItem
        {
            OwnerUserId = shared ? null : userId,
            AddedByUserId = userId,
            Name = name,
            Barcode = barcode,
            KcalPer100g = per100.Kcal,
            ProteinPer100g = per100.Protein,
            CarbsPer100g = per100.Carbs,
            FatPer100g = per100.Fat,
            FiberPer100g = per100.Fiber,
            SaturatedFatPer100g = per100.SaturatedFat,
            DefaultServingGrams = servingGrams,
            Unit = unit,
            Source = FoodSource.Manual,
            Category = category,
        };
        db.FoodItems.Add(item);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation())
        {
            // Someone saved the same barcode between the check above and this insert.
            db.Entry(item).State = EntityState.Detached;
            throw taken;
        }

        return item;
    }

    /// <summary>
    /// What a food typed in by hand must satisfy, whether it is new or being changed. Returns the name trimmed and the
    /// barcode as digits, or null when there is none.
    /// </summary>
    public static (string Name, string? Barcode) CheckManual(string? name, string? barcode, Per100g per100, decimal? servingGrams, FoodUnit unit, FoodCategory? category)
    {
        if (!Enum.IsDefined(unit) || (category is { } chosen && !Enum.IsDefined(chosen)))
        {
            throw new ValidationException("This food form is out of date. Check whether it was saved, then reload before trying again.");
        }

        name = name?.Trim() ?? "";
        if (name.Length is 0 or > 200)
        {
            throw new ValidationException("Name must be 1 to 200 characters.", nameof(name));
        }

        if (FoodMath.Validate(servingGrams ?? 100, per100) is { } error)
        {
            throw new ValidationException(error);
        }

        barcode = string.IsNullOrWhiteSpace(barcode) ? null : Barcodes.Normalize(barcode);
        if (barcode is not null && !Barcodes.IsValid(barcode))
        {
            throw new ValidationException("That isn't a valid EAN or UPC barcode.");
        }

        return (name, barcode);
    }

    private static string Clip(string s) => s.Length > 200 ? s[..200] : s;
}
