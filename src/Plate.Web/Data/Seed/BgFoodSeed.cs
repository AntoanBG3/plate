using Plate.Core.Text;
using System.Globalization;
using Plate.Core.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Plate.Web.Data.Seed;

/// <summary>
/// Imports Data/Seed/bg-foods.csv (built by tools/foods): products sold in Bulgaria from Open Food Facts and the
/// hand-curated foods, and then the private bg-dishes.csv when <c>Seed:DishesPath</c> names one: Bulgarian generic foods
/// and dishes compiled from public tables, which are not published with the code. Runs on every start and only adds what is missing,
/// so a newer file adds its new rows: products by barcode, generic foods by Bulgarian name. A generic food seeded before
/// the file had piece weights and a values basis gets them (<see cref="AddPiecesAndBasisAsync"/>), and so does any food
/// seeded before it had categories (<see cref="AddCategoriesAsync"/>) and any product seeded before it had English names
/// (<see cref="AddEnglishNamesAsync"/>).
/// </summary>
public static class BgFoodSeed
{
    public static readonly string DefaultPath = Path.Combine(AppContext.BaseDirectory, "Data", "Seed", "bg-foods.csv");

    /// <summary>
    /// The private dishes file from <c>Seed:DishesPath</c>, relative to the content root, or null when none is configured.
    /// The file has the same columns as bg-foods.csv; without it the app runs with the published foods only.
    /// </summary>
    public static string? DishesPath(IConfiguration config, string contentRoot) =>
        config["Seed:DishesPath"] is { Length: > 0 } path ? Path.GetFullPath(path, contentRoot) : null;

    /// <summary>
    /// The barcodes of the products in the file. Every start can put back parts of these (a cleared category, fiber or
    /// serving, a name, a deleted row), so a correction to one belongs in the file.
    /// </summary>
    public static IEnumerable<string> ProductBarcodes(string path) =>
        !File.Exists(path) ? [] : File.ReadLines(path).Skip(1).Select(UsdaSeed.ParseCsvLine).Where(f => f.Count > 1 && f[0] == "product").Select(f => f[1]);

    public static async Task SeedAsync(AppDbContext db, string path, CancellationToken ct)
    {
        if (!File.Exists(path))
        {
            return;
        }

        var foods = db.FoodItems.IgnoreQueryFilters();
        // Only shared foods: a private food may carry the same barcode (SPEC 4) and must not stop the shared product.
        var barcodes = (await foods.Where(f => f.Barcode != null && f.OwnerUserId == null).Select(f => f.Barcode!).ToListAsync(ct)).ToHashSet();
        // Compared normalised, so a stored name from before MixedScript (fixed at startup) isn't seeded a second time.
        var references = (await foods.Where(f => f.Source == FoodSource.Reference && f.NameBg != null).Select(f => f.NameBg!).ToListAsync(ct))
            .Select(MixedScript.Normalize).ToHashSet();

        var items = new List<FoodItem>();
        var extras = new Dictionary<string, (decimal? Fiber, decimal? Saturated)>(StringComparer.Ordinal);
        var pieces = new Dictionary<string, ((decimal Kcal, decimal Protein, decimal Carbs, decimal Fat) Values, decimal? Piece, bool Estimated)>(StringComparer.Ordinal);
        var categories = new Dictionary<string, FoodCategory>(StringComparer.Ordinal);
        var englishNames = new Dictionary<string, (string Bulgarian, string English)>(StringComparer.Ordinal);
        foreach (var line in File.ReadLines(path).Skip(1))
        {
            // kind,barcode,name_bg,name_en,brand,kcal,protein,carbs,fat,serving_g,source,fiber,satfat,piece_g,basis,category
            // basis: "label" (printed values), "estimate" (computed from a recipe) or empty (a composition table or Open Food Facts).
            var f = UsdaSeed.ParseCsvLine(line);
            if (f.Count < 11 || f[2].Length == 0)
            {
                continue;
            }

            var product = f[0] == "product";
            // Scraped names can hide a Latin letter in a Cyrillic word ("чипc"); searches typed on a keyboard miss them.
            var nameBg = UsdaSeed.Cut(MixedScript.Normalize(f[2]));
            var name = f[3].Length == 0 ? nameBg : UsdaSeed.Cut(MixedScript.Normalize(f[3]));
            if (product && name != nameBg)
            {
                englishNames.TryAdd(f[1], (nameBg, name));
            }
            var (fiber, saturated) = (Optional(f, 11), Optional(f, 12));
            var (piece, estimated) = (Optional(f, 13), f.Count > 14 && f[14] == "estimate");
            if (!product && (piece is not null || estimated))
            {
                pieces.TryAdd(MixedScript.Normalize(f[2]), ((D(f[5]), D(f[6]), D(f[7]), D(f[8])), piece, estimated));
            }
            if (product && (fiber is not null || saturated is not null))
            {
                extras.TryAdd(f[1], (fiber, saturated));
            }
            var category = UsdaSeed.Category(f, 15);
            if (category is { } known)
            {
                categories.TryAdd(product ? f[1] : MixedScript.Normalize(f[2]), known);
            }

            if (product ? !barcodes.Add(f[1]) : !references.Add(MixedScript.Normalize(f[2])))
            {
                continue;
            }

            items.Add(new FoodItem
            {
                Name = name,
                NameBg = nameBg,
                Brand = f[4].Length == 0 ? null : UsdaSeed.Cut(MixedScript.Normalize(f[4])),
                Barcode = product ? f[1] : null,
                KcalPer100g = D(f[5]),
                ProteinPer100g = D(f[6]),
                CarbsPer100g = D(f[7]),
                FatPer100g = D(f[8]),
                FiberPer100g = fiber,
                SaturatedFatPer100g = saturated,
                DefaultServingGrams = f[9].Length == 0 ? null : D(f[9]),
                PieceGrams = piece,
                ValuesEstimated = estimated,
                Category = category,
                Source = product && FromOpenFoodFacts(f[10]) ? FoodSource.OpenFoodFacts : FoodSource.Reference,
            });
        }

        await UsdaSeed.InsertInChunksAsync(db, items, ct);
        await AddFiberAndSaturatedFatAsync(db, extras, ct);
        await AddPiecesAndBasisAsync(db, pieces, ct);
        await AddCategoriesAsync(db, categories, ct);
        await AddEnglishNamesAsync(db, englishNames, ct);
    }

    /// <summary>
    /// Products seeded before the CSV had English names carry the Bulgarian one twice, so an English search missed them;
    /// they get theirs, by barcode. A product whose names have changed since keeps them.
    /// </summary>
    private static async Task AddEnglishNamesAsync(AppDbContext db, Dictionary<string, (string Bulgarian, string English)> names, CancellationToken ct)
    {
        if (names.Count == 0)
        {
            return;
        }

        var untranslated = await db.FoodItems.IgnoreQueryFilters()
            .Where(f => f.OwnerUserId == null && f.Source == FoodSource.OpenFoodFacts && f.Barcode != null && f.Name == f.NameBg)
            .ToListAsync(ct);
        foreach (var item in untranslated)
        {
            if (names.TryGetValue(item.Barcode!, out var name) && item.NameBg == name.Bulgarian)
            {
                item.Name = name.English;
            }
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Shared foods seeded before the CSV had categories get them: products by barcode, generic foods by Bulgarian name.
    /// Not one typed in by hand, whose category the account that added it may have cleared.
    /// </summary>
    private static async Task AddCategoriesAsync(AppDbContext db, Dictionary<string, FoodCategory> categories, CancellationToken ct)
    {
        if (categories.Count == 0)
        {
            return; // a dishes file without the column
        }

        var without = await db.FoodItems.IgnoreQueryFilters()
            .Where(f => f.OwnerUserId == null && f.Category == null && f.Source != FoodSource.Manual && (f.Barcode != null || f.Source == FoodSource.Reference))
            .ToListAsync(ct);
        foreach (var item in without)
        {
            if (categories.TryGetValue(item.Barcode ?? item.NameBg ?? "", out var category))
            {
                item.Category = category;
            }
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Shared generic foods seeded before the CSV had piece weights and a values basis get them, by Bulgarian name and
    /// values: a dish another file has under the same name isn't this one, so its values aren't these estimates. Only
    /// a missing piece weight is filled and the estimate flag only set, so a start with nothing new writes nothing.
    /// </summary>
    private static async Task AddPiecesAndBasisAsync(AppDbContext db, Dictionary<string, ((decimal Kcal, decimal Protein, decimal Carbs, decimal Fat) Values, decimal? Piece, bool Estimated)> pieces, CancellationToken ct)
    {
        if (pieces.Count == 0)
        {
            return;
        }

        var names = pieces.Keys.ToList();
        var stale = await db.FoodItems.IgnoreQueryFilters()
            .Where(f => f.OwnerUserId == null && f.Source == FoodSource.Reference && f.NameBg != null && names.Contains(f.NameBg))
            .Where(f => f.PieceGrams == null || !f.ValuesEstimated)
            .ToListAsync(ct);
        foreach (var item in stale)
        {
            var (values, piece, estimated) = pieces[item.NameBg!];
            if ((item.KcalPer100g, item.ProteinPer100g, item.CarbsPer100g, item.FatPer100g) != values) continue; // another source's food of the same name
            item.PieceGrams ??= piece;
            item.ValuesEstimated |= estimated;
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Products seeded before the CSV had fiber and saturated fat get them, by barcode, where both are still unknown.
    /// Shared foods only, and none typed in by hand: those are for the account that added them to fill in.
    /// </summary>
    private static async Task AddFiberAndSaturatedFatAsync(AppDbContext db, Dictionary<string, (decimal? Fiber, decimal? Saturated)> extras, CancellationToken ct)
    {
        var codes = extras.Keys.ToList();
        var missing = await db.FoodItems.IgnoreQueryFilters()
            .Where(f => f.OwnerUserId == null && f.Source != FoodSource.Manual && f.Barcode != null && codes.Contains(f.Barcode) && f.FiberPer100g == null && f.SaturatedFatPer100g == null)
            .ToListAsync(ct);
        foreach (var item in missing)
        {
            (item.FiberPer100g, item.SaturatedFatPer100g) = extras[item.Barcode!];
        }

        await db.SaveChangesAsync(ct);
    }

    // A product read from its maker's own label page has a barcode too, but isn't Open Food Facts': the app must neither
    // name that as its source nor refresh it from there.
    private static bool FromOpenFoodFacts(string source) =>
        source.Length == 0 || Uri.TryCreate(source, UriKind.Absolute, out var url) && url.Host.EndsWith("openfoodfacts.org", StringComparison.Ordinal);

    private static decimal? Optional(List<string> fields, int index) =>
        fields.Count > index && fields[index].Length > 0 ? D(fields[index]) : null;

    private static decimal D(string s) => decimal.Round(decimal.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture), 2);
}
