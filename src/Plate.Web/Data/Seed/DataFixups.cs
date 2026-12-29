using System.Net;
using System.Text.RegularExpressions;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Core.Text;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Data.Seed;

/// <summary>How many rows each startup correction changed; all zero on a start that had nothing to do.</summary>
public sealed record FixupCounts(int ReferenceFoods, int RetiredProducts, int PortionWeights, int QuickNames, int HtmlNames, int MixedScriptNames, int UsdaNames, int ProductNames, int ReferenceFiber, int RecipeValues)
{
    public int Total => ReferenceFoods + RetiredProducts + PortionWeights + QuickNames + HtmlNames + MixedScriptNames + UsdaNames + ProductNames + ReferenceFiber + RecipeValues;
}

/// <summary>
/// Corrections to stored data, run at startup after the seeds. Each is idempotent: run again, it finds nothing to change.
/// Most have done their work after one start; saved recipes catch up whenever a food gains a value.
/// </summary>
public static class DataFixups
{
    /// <summary>The default names quick entries used to be saved with, in English and Bulgarian.</summary>
    private static readonly string[] OldQuickNames = ["Quick add", "Бързо добавяне"];

    /// <summary>
    /// Bulgarian names of USDA foods that were wrong in usda-foods.csv beyond a look-alike letter (a garbled word, a
    /// misspelling), by English name; the CSV is fixed too. Found on wizard after the Phase 11 deploy.
    /// </summary>
    private static readonly Dictionary<string, string> UsdaBgCorrections = new(StringComparer.Ordinal)
    {
        ["Pork, fresh, variety meats and by-products, leaf fat, raw"] = "Свинска вътрешна мас, сурова",
        ["Salad dressing, thousand island dressing, fat-free"] = "Дресинг Хиляда острова, обезмаслен",
        ["Salad dressing, thousand island dressing, reduced fat"] = "Дресинг Хиляда острова, с намалена масленост",
    };

    /// <summary>Corrections to Bulgarian reference foods from the 2026-11-21 audit (reports/reference-foods-audit.md).</summary>
    public static readonly string ReferenceFixesPath = Path.Combine(AppContext.BaseDirectory, "Data", "Seed", "reference-fixes.csv");

    /// <summary>Name and translation corrections to Open Food Facts products seeded from bg-foods.csv.</summary>
    public static readonly string ProductNameFixesPath = Path.Combine(AppContext.BaseDirectory, "Data", "Seed", "product-name-fixes.csv");

    /// <summary>Open Food Facts products whose values were wrong enough to retire (2026-11-24 QA).</summary>
    public static readonly string RetiredProductsPath = Path.Combine(AppContext.BaseDirectory, "Data", "Seed", "retired-products.csv");

    /// <summary>What a piece or a serving of a shared food weighs, where its own source doesn't say (SPEC 6.3).</summary>
    public static readonly string PortionWeightsPath = Path.Combine(AppContext.BaseDirectory, "Data", "Seed", "portion-weights.csv");

    /// <summary>Fiber for Bulgarian reference foods, whose own tables have none (SPEC 6.3).</summary>
    public static readonly string ReferenceFiberPath = Path.Combine(AppContext.BaseDirectory, "Data", "Seed", "reference-fiber.csv");

    public static async Task<FixupCounts> RunAsync(AppDbContext db, CancellationToken ct, string? referenceFixes = null, string? retiredProducts = null, string? portionWeights = null, string? referenceFiber = null, string? productNameFixes = null)
    {
        var referenceFoods = await FixReferenceFoodsAsync(db, referenceFixes ?? ReferenceFixesPath, ct);
        var retired = await RetireProductsAsync(db, retiredProducts ?? RetiredProductsPath, ct);
        var portions = await AddPortionWeightsAsync(db, portionWeights ?? PortionWeightsPath, ct);

        // Quick entries left unnamed were stored as "Quick add" in the language of the moment, so the other
        // language showed it untranslated; they are now stored empty and named when shown (Phase 11).
        var quickNames = await db.FoodLog.IgnoreQueryFilters()
            .Where(e => e.Source == EntrySource.Quick && OldQuickNames.Contains(e.Description))
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Description, ""), ct);
        quickNames += await db.SavedMealItems.IgnoreQueryFilters()
            .Where(i => i.Grams == 0 && i.FoodItemId == null && OldQuickNames.Contains(i.Description))
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.Description, ""), ct);

        var htmlNames = await DecodeProductNamesAsync(db, ct);

        // Food names with a look-alike letter from the other alphabet inside a word ("чипc", "Мousse"), stored before
        // the seed normalised them. Postgres finds the candidates; MixedScript decides and fixes.
        var mixed = await db.FoodItems
            .FromSqlRaw("""
                SELECT * FROM "FoodItems"
                WHERE "Name" ~ '[А-Яа-я][A-Za-z]|[A-Za-z][А-Яа-я]' OR "NameBg" ~ '[А-Яа-я][A-Za-z]|[A-Za-z][А-Яа-я]'
                   OR "Brand" ~ '[А-Яа-я][A-Za-z]|[A-Za-z][А-Яа-я]'
                """)
            .IgnoreQueryFilters()
            .ToListAsync(ct);
        foreach (var food in mixed)
        {
            food.Name = MixedScript.Normalize(food.Name);
            food.NameBg = food.NameBg is null ? null : MixedScript.Normalize(food.NameBg);
            food.Brand = food.Brand is null ? null : MixedScript.Normalize(food.Brand);
        }

        var mixedNames = await db.SaveChangesAsync(ct);

        var usdaNames = 0;
        foreach (var (name, bg) in UsdaBgCorrections)
        {
            usdaNames += await db.FoodItems.IgnoreQueryFilters()
                .Where(f => f.Source == FoodSource.Usda && f.Name == name && f.NameBg != bg)
                .ExecuteUpdateAsync(s => s.SetProperty(f => f.NameBg, bg), ct);
        }

        var productNames = await FixProductNamesAsync(db, productNameFixes ?? ProductNameFixesPath, ct);

        // Recipes last: they take what the seeds and the steps above found out about their ingredients.
        var fiber = await SetReferenceFiberAsync(db, referenceFiber ?? ReferenceFiberPath, ct);
        var recipes = await CompleteRecipesAsync(db, ct);
        return new FixupCounts(referenceFoods, retired, portions, quickNames, htmlNames, mixedNames, usdaNames, productNames, fiber, recipes);
    }

    /// <summary>
    /// Open Food Facts has names with HTML codes in them ("Кренвирши &amp;quot;Стара планина&amp;quot;"), stored as they came
    /// before the lookup and the seed decoded them. The short names kept for these products go by the full name
    /// (<see cref="FoodShortName.SourceName"/>), so they change with it instead of being asked for again.
    /// </summary>
    private static async Task<int> DecodeProductNamesAsync(AppDbContext db, CancellationToken ct)
    {
        const string code = "&([a-zA-Z]+|#[0-9]+|#x[0-9a-fA-F]+);";
        var foods = await db.FoodItems.IgnoreQueryFilters()
            .Where(f => f.Source == FoodSource.OpenFoodFacts
                && (Regex.IsMatch(f.Name, code) || Regex.IsMatch(f.NameBg!, code) || Regex.IsMatch(f.Brand!, code)))
            .ToListAsync(ct);
        if (foods.Count == 0)
        {
            return 0;
        }

        foreach (var food in foods)
        {
            food.Name = WebUtility.HtmlDecode(food.Name);
            food.NameBg = WebUtility.HtmlDecode(food.NameBg);
            food.Brand = WebUtility.HtmlDecode(food.Brand);
        }

        var ids = foods.Select(f => f.Id).ToList();
        foreach (var shortName in await db.FoodShortNames.Where(s => ids.Contains(s.FoodItemId)).ToListAsync(ct))
        {
            shortName.SourceName = WebUtility.HtmlDecode(shortName.SourceName);
        }

        return await db.SaveChangesAsync(ct);
    }

    /// <summary>The barcodes in retired-products.csv: scanned again, such a product goes at the next start while it has its old energy.</summary>
    public static IEnumerable<string> RetiredBarcodes() =>
        !File.Exists(RetiredProductsPath) ? [] : File.ReadLines(RetiredProductsPath).Skip(1).Where(l => l.Trim().Length > 0).Select(l => UsdaSeed.ParseCsvLine(l)[0]);

    /// <summary>
    /// Shared Open Food Facts products whose values are wrong for what they are, listed by barcode with the energy they
    /// were cached with: a 134 kcal "Мюсли" stood for every typed muesli, since same-named products go in as one food.
    /// Only a row still at that energy is removed, so one corrected since stays. Logged entries keep the totals they were
    /// saved with (their link is cleared), and words remembered for the product are forgotten. The seed no longer has
    /// them, so a later start doesn't add them back; a scan of the barcode asks Open Food Facts again.
    /// </summary>
    private static async Task<int> RetireProductsAsync(AppDbContext db, string path, CancellationToken ct)
    {
        if (!File.Exists(path))
        {
            return 0;
        }

        var count = 0;
        foreach (var line in File.ReadLines(path).Skip(1).Where(l => l.Trim().Length > 0))
        {
            // barcode,kcal,reason
            var f = UsdaSeed.ParseCsvLine(line);
            var (barcode, kcal) = (f[0], decimal.Parse(f[1], System.Globalization.CultureInfo.InvariantCulture));
            count += await db.FoodItems.IgnoreQueryFilters()
                .Where(x => x.OwnerUserId == null && x.Source == FoodSource.OpenFoodFacts && x.Barcode == barcode && x.KcalPer100g == kcal)
                .ExecuteDeleteAsync(ct);
        }

        return count;
    }

    /// <summary>
    /// Piece and serving weights for shared foods that had none, so a banana from Search starts at one piece and мусака at
    /// a plate, not at 100 g (QA 2026-11-24 L5). Each row names a USDA food by its English name ("usda"), a reference food
    /// by its Bulgarian one ("reference") or a product by its barcode ("barcode"), with its source. Only a missing weight is
    /// filled, so one set by hand stays and a start after the fix writes nothing.
    /// </summary>
    private static async Task<int> AddPortionWeightsAsync(AppDbContext db, string path, CancellationToken ct)
    {
        if (!File.Exists(path))
        {
            return 0;
        }

        // match,key,piece_g,serving_g,source
        var weights = File.ReadLines(path).Skip(1).Where(l => l.Trim().Length > 0).Select(UsdaSeed.ParseCsvLine)
            .ToDictionary(f => (Match: f[0], Key: f[1]), f => (Piece: UsdaSeed.Optional(f, 2), Serving: UsdaSeed.Optional(f, 3)));
        string[] Keys(string match) => [.. weights.Keys.Where(k => k.Match == match).Select(k => k.Key)];
        var (usda, reference, barcodes) = (Keys("usda"), Keys("reference"), Keys("barcode"));
        var foods = await db.FoodItems.IgnoreQueryFilters()
            .Where(f => f.OwnerUserId == null && (f.PieceGrams == null || f.DefaultServingGrams == null))
            .Where(f => (f.Source == FoodSource.Usda && usda.Contains(f.Name))
                || (f.Source == FoodSource.Reference && reference.Contains(f.NameBg!))
                || (f.Source == FoodSource.OpenFoodFacts && barcodes.Contains(f.Barcode!)))
            .ToListAsync(ct);
        foreach (var food in foods)
        {
            var (piece, serving) = weights[food.Source switch
            {
                FoodSource.Usda => ("usda", food.Name),
                FoodSource.Reference => ("reference", food.NameBg!),
                _ => ("barcode", food.Barcode!),
            }];
            food.PieceGrams ??= piece;
            food.DefaultServingGrams ??= serving;
        }

        return await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Fiber for the shared reference foods listed by Bulgarian name in reference-fiber.csv, where it is still unknown: the
    /// tables they come from have no fiber column (SPEC 6.3). Psyllium husk and inulin are stored with no energy, so a
    /// recipe would not notice that their fiber is missing (SPEC 5.12).
    /// </summary>
    private static async Task<int> SetReferenceFiberAsync(AppDbContext db, string path, CancellationToken ct)
    {
        if (!File.Exists(path))
        {
            return 0;
        }

        // name_bg,name_en,kind,fiber
        var fiber = File.ReadLines(path).Skip(1).Where(l => l.Trim().Length > 0).Select(UsdaSeed.ParseCsvLine).ToDictionary(f => f[0], f => UsdaSeed.D(f[3]));
        var names = fiber.Keys.ToArray();
        var foods = await db.FoodItems.IgnoreQueryFilters()
            .Where(f => f.OwnerUserId == null && f.Source == FoodSource.Reference && f.FiberPer100g == null && names.Contains(f.NameBg!))
            .ToListAsync(ct);
        foreach (var food in foods)
        {
            food.FiberPer100g = fiber[food.NameBg!];
        }

        return await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Saved recipes keep a copy of their ingredients' values (SPEC 5.12), so a food that got its fiber or saturated fat
    /// later doesn't reach them by itself. An ingredient's unknown value is taken from its food, as long as the food still
    /// has the energy and macros the ingredient was saved with; then the recipe's own fiber or saturated fat is worked out
    /// again, also when it was known, since it added up without that ingredient. An ingredient's known values, energy and
    /// macros stay as they are, and so do entries logged from the recipe.
    /// </summary>
    private static async Task<int> CompleteRecipesAsync(AppDbContext db, CancellationToken ct)
    {
        var found = await (
            from i in db.RecipeIngredients.IgnoreQueryFilters()
            join f in db.FoodItems on i.FoodItemId equals f.Id
            where (i.FiberPer100g == null && f.FiberPer100g != null) || (i.SaturatedFatPer100g == null && f.SaturatedFatPer100g != null)
            where i.KcalPer100g == f.KcalPer100g && i.ProteinPer100g == f.ProteinPer100g && i.CarbsPer100g == f.CarbsPer100g && i.FatPer100g == f.FatPer100g
            select new { i.Id, i.RecipeFoodItemId, f.FiberPer100g, f.SaturatedFatPer100g }).ToDictionaryAsync(x => x.Id, ct);
        if (found.Count == 0)
        {
            return 0;
        }

        var ids = found.Values.Select(x => x.RecipeFoodItemId).Distinct().ToList();
        var recipes = await db.Recipes.IgnoreQueryFilters().Include(r => r.FoodItem).Include(r => r.Ingredients).Where(r => ids.Contains(r.FoodItemId)).ToListAsync(ct);
        foreach (var recipe in recipes)
        {
            var (fiber, saturated) = (false, false);
            foreach (var ingredient in recipe.Ingredients)
            {
                if (found.TryGetValue(ingredient.Id, out var food))
                {
                    fiber |= ingredient.FiberPer100g is null && food.FiberPer100g is not null;
                    saturated |= ingredient.SaturatedFatPer100g is null && food.SaturatedFatPer100g is not null;
                    ingredient.FiberPer100g ??= food.FiberPer100g;
                    ingredient.SaturatedFatPer100g ??= food.SaturatedFatPer100g;
                }
            }

            var values = RecipeMath.Calculate(recipe.Ingredients.Select(i => new RecipePart(i.Grams,
                new Per100g(i.KcalPer100g, i.ProteinPer100g, i.CarbsPer100g, i.FatPer100g, i.FiberPer100g, i.SaturatedFatPer100g))).ToList(), recipe.YieldGrams).Per100;
            if (fiber)
            {
                recipe.FoodItem.FiberPer100g = values.Fiber ?? recipe.FoodItem.FiberPer100g;
            }

            if (saturated)
            {
                recipe.FoodItem.SaturatedFatPer100g = values.SaturatedFat ?? recipe.FoodItem.SaturatedFatPer100g;
            }
        }

        try
        {
            return await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Someone saved or deleted one of these recipes in the meantime, through the version still running beside this
            // start or beside a command. Nothing was written; the next start does it, and the app must not fail to start.
            db.ChangeTracker.Clear();
            return 0;
        }
    }

    /// <summary>
    /// Shared reference foods whose values or English link were wrong: each row of the fixes file names a food by its
    /// Bulgarian name and the energy it was seeded with, and gives the English name and values to use (an empty English
    /// name for a product, which then goes by its Bulgarian one). Only a row still at its old energy is changed, so a
    /// food corrected by hand since is left alone, and a start after the fix writes nothing. A row that keeps the energy
    /// matches on every start, so its blank fiber or saturated fat leaves what the food has. Logged entries keep the totals
    /// they were saved with.
    /// </summary>
    private static async Task<int> FixReferenceFoodsAsync(AppDbContext db, string path, CancellationToken ct)
    {
        if (!File.Exists(path))
        {
            return 0;
        }

        foreach (var line in File.ReadLines(path).Skip(1).Where(l => l.Trim().Length > 0))
        {
            // name_bg,old_kcal,name_en,kcal,protein,carbs,fat,fiber,satfat
            var f = UsdaSeed.ParseCsvLine(line);
            var (nameBg, oldKcal) = (f[0], UsdaSeed.D(f[1]));
            var rows = await db.FoodItems.IgnoreQueryFilters()
                .Where(x => x.OwnerUserId == null && x.Source == FoodSource.Reference && x.NameBg == nameBg && x.KcalPer100g == oldKcal)
                .ToListAsync(ct);
            foreach (var food in rows)
            {
                var sameEnergy = UsdaSeed.D(f[3]) == oldKcal;
                food.Name = f[2].Length == 0 ? nameBg : f[2];
                food.KcalPer100g = UsdaSeed.D(f[3]);
                food.ProteinPer100g = UsdaSeed.D(f[4]);
                food.CarbsPer100g = UsdaSeed.D(f[5]);
                food.FatPer100g = UsdaSeed.D(f[6]);
                food.FiberPer100g = UsdaSeed.Optional(f, 7) ?? (sameEnergy ? food.FiberPer100g : null);
                food.SaturatedFatPer100g = UsdaSeed.Optional(f, 8) ?? (sameEnergy ? food.SaturatedFatPer100g : null);
            }
        }

        return await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Shared Open Food Facts products whose Bulgarian or English name was wrong in bg-foods.csv: each row names the
    /// product by barcode and the old names it was seeded with. Only a row still carrying those old names is updated, so
    /// one changed or refreshed since stays, and a second start writes nothing. Cached short names for changed products
    /// are dropped so they are regenerated from the fixed names.
    /// </summary>
    private static async Task<int> FixProductNamesAsync(AppDbContext db, string path, CancellationToken ct)
    {
        if (!File.Exists(path))
        {
            return 0;
        }

        // barcode,old_name_bg,name_bg,old_name_en,name_en
        var fixes = File.ReadLines(path).Skip(1).Where(l => l.Trim().Length > 0).Select(UsdaSeed.ParseCsvLine)
            .ToDictionary(f => f[0], f => (OldBg: f[1], NewBg: f[2], OldEn: f[3], NewEn: f[4]), StringComparer.Ordinal);
        if (fixes.Count == 0)
        {
            return 0;
        }

        var codes = fixes.Keys.ToArray();
        var foods = await db.FoodItems.IgnoreQueryFilters()
            .Where(f => f.OwnerUserId == null && f.Source == FoodSource.OpenFoodFacts && f.Barcode != null && codes.Contains(f.Barcode))
            .ToListAsync(ct);
        var changed = new List<int>();
        foreach (var food in foods)
        {
            var fix = fixes[food.Barcode!];
            if (food.NameBg == fix.OldBg && food.Name == fix.OldEn && (fix.NewBg != fix.OldBg || fix.NewEn != fix.OldEn))
            {
                food.NameBg = UsdaSeed.Cut(MixedScript.Normalize(fix.NewBg));
                food.Name = UsdaSeed.Cut(MixedScript.Normalize(fix.NewEn));
                changed.Add(food.Id);
            }
        }

        if (changed.Count == 0)
        {
            return 0;
        }

        var staleShortNames = await db.FoodShortNames.Where(s => changed.Contains(s.FoodItemId)).ToListAsync(ct);
        db.FoodShortNames.RemoveRange(staleShortNames);
        await db.SaveChangesAsync(ct);
        return changed.Count;
    }
}
