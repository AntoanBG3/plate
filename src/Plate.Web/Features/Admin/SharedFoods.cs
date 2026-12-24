using Microsoft.EntityFrameworkCore;
using Npgsql;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Core.Text;
using Plate.Web.Data;
using Plate.Web.Features.Food;
using Plate.Web.Features.Localization;

namespace Plate.Web.Features.Admin;

/// <summary>A shared food as typed in its form; null is a field left empty.</summary>
/// <param name="Estimated">The values are worked out from a recipe, not printed on a label or in a table.</param>
public record SharedFoodInput(string? Name, string? NameBg, string? Brand, string? Barcode, FoodCategory? Category, FoodUnit Unit,
    decimal? Kcal, decimal? Protein, decimal? Carbs, decimal? Fat, decimal? SaturatedFat, decimal? Fiber,
    decimal? ServingGrams, decimal? PieceGrams, decimal? PackGrams, bool Estimated)
{
    /// <summary>The form filled in with a food's values.</summary>
    public static SharedFoodInput From(FoodItem food) => new(food.Name, food.NameBg, food.Brand, food.Barcode, food.Category, food.Unit,
        food.KcalPer100g, food.ProteinPer100g, food.CarbsPer100g, food.FatPer100g, food.SaturatedFatPer100g, food.FiberPer100g,
        food.DefaultServingGrams, food.PieceGrams, food.PackGrams, food.ValuesEstimated);
}

/// <summary>How the shared foods are sorted.</summary>
public enum FoodSort
{
    Name,
    Newest,
    MostEnergy,
    MostProtein,
}

/// <summary>What the list of shared foods shows; a null filter lets everything through.</summary>
public record FoodQuery(string? Q = null, FoodCategory? Category = null, FoodSource? Source = null, FoodSort Sort = FoodSort.Name);

/// <summary>One page of the shared foods.</summary>
/// <param name="Total">How many there are on all the pages.</param>
/// <param name="Number">Which page this is, from 1.</param>
public record FoodPage(IReadOnlyList<FoodItem> Foods, int Total, int Number)
{
    public const int Size = 50;

    public int Pages => Math.Max(1, (Total + Size - 1) / Size);
}

/// <summary>
/// The foods everyone has, as the administrator keeps them (SPEC 14.14): finding, adding, changing and deleting. The foods and
/// recipes users keep for themselves can't be reached from here.
/// </summary>
public class SharedFoods(AppDbContext db, AdminAuditLog audit, TimeProvider time)
{
    /// <summary>Where a shared food can come from, for the filter.</summary>
    public static readonly IReadOnlyList<FoodSource> Sources = [FoodSource.Reference, FoodSource.Usda, FoodSource.OpenFoodFacts, FoodSource.Manual];

    private const int MaxTextLength = 200;
    private const decimal MaxPackGrams = 10000;

    /// <summary>
    /// A page of them. Every word of the search has to be in a name or the brand; a number also finds a barcode that starts
    /// with it. A page past the last one shows the last.
    /// </summary>
    public async Task<FoodPage> ListAsync(FoodQuery query, int page, CancellationToken ct)
    {
        var foods = Shared().AsNoTracking();
        foreach (var word in (query.Q ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Take(8))
        {
            var text = word.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
            var (inside, start) = ($"%{text}%", $"{text}%");
            foods = foods.Where(f => EF.Functions.ILike(f.Name, inside, "\\") || EF.Functions.ILike(f.NameBg!, inside, "\\")
                || EF.Functions.ILike(f.Brand!, inside, "\\") || EF.Functions.ILike(f.Barcode!, start, "\\"));
        }

        if (query.Category is { } category)
        {
            foods = foods.Where(f => f.Category == category);
        }

        if (query.Source is { } source)
        {
            foods = foods.Where(f => f.Source == source);
        }

        var total = await foods.CountAsync(ct);
        var number = Math.Clamp(page, 1, new FoodPage([], total, 1).Pages);
        var bulgarian = Localizer.IsBulgarian;
        var sorted = query.Sort switch
        {
            FoodSort.Newest => foods.OrderByDescending(f => f.Id),
            FoodSort.MostEnergy => foods.OrderByDescending(f => f.KcalPer100g).ThenBy(f => f.Id),
            FoodSort.MostProtein => foods.OrderByDescending(f => f.ProteinPer100g).ThenBy(f => f.Id),
            _ => foods.OrderBy(f => bulgarian ? f.NameBg ?? f.Name : f.Name).ThenBy(f => f.Id),
        };
        return new FoodPage(await sorted.Skip((number - 1) * FoodPage.Size).Take(FoodPage.Size).ToListAsync(ct), total, number);
    }

    public async Task<FoodItem> GetAsync(int id, CancellationToken ct) =>
        await Shared().SingleOrDefaultAsync(f => f.Id == id, ct) ?? throw new NotFoundException("Food not found.");

    /// <summary>Adds a food for everyone. It isn't marked as added by another user, since it is the app's own.</summary>
    public async Task<FoodItem> AddAsync(SharedFoodInput input, CancellationToken ct)
    {
        var food = new FoodItem { Source = FoodSource.Manual };
        Set(food, input);
        db.FoodItems.Add(food);
        await SaveAsync(AuditActions.FoodCreate, food, ct);
        return food;
    }

    /// <summary>
    /// Changes a food for everyone, from the next time it is logged: an entry keeps the name, amount and totals it was logged
    /// with, and saved meals and recipes that contain it stay as they are too.
    /// </summary>
    public async Task UpdateAsync(int id, SharedFoodInput input, CancellationToken ct)
    {
        var food = await GetAsync(id, ct);
        var before = (food.Name, food.NameBg, State: FoodStates.FromName(food.Name, food.NameBg), Key: SeedKey(food));
        // Read before the new name: past days say raw or cooked by the old one.
        var after = new FoodItem();
        Set(after, input);
        if (FoodStates.FromName(after.Name, after.NameBg) != before.State)
        {
            await OwnFoodService.KeepLabelsAsync(db.FoodLog.IgnoreQueryFilters(), food, ct);
        }

        Set(food, input);
        if (before.Key != SeedKey(food))
        {
            await KeepOutAsync(before.Key, ct);
        }

        await SaveAsync(AuditActions.FoodUpdate, food, ct);
    }

    /// <summary>
    /// Deletes a food for everyone. The foreign keys are set to null, so entries, saved meals and recipes stay as they are. A
    /// deleted product that is scanned again comes back from Open Food Facts.
    /// </summary>
    public async Task DeleteAsync(int id, CancellationToken ct)
    {
        var food = await GetAsync(id, ct);
        if (FoodStates.FromName(food.Name, food.NameBg) != FoodState.NotApplicable)
        {
            await OwnFoodService.KeepLabelsAsync(db.FoodLog.IgnoreQueryFilters(), food, ct);
        }

        await KeepOutAsync(SeedKey(food), ct);
        db.FoodItems.Remove(food);
        await SaveAsync(AuditActions.FoodDelete, food, ct);
    }

    private IQueryable<FoodItem> Shared() => db.FoodItems.Where(f => f.OwnerUserId == null);

    /// <summary>What the seed files know the food by (<see cref="Data.Seed.BgFoodSeed"/>); null for one they can't bring back.</summary>
    private static string? SeedKey(FoodItem food) => food switch
    {
        { Barcode: { } barcode } => RemovedSeedFood.BarcodePrefix + barcode,
        { Source: FoodSource.Reference, NameBg: { } name } => RemovedSeedFood.ReferencePrefix + MixedScript.Normalize(name),
        _ => null,
    };

    /// <summary>Remembers a food that is gone from under this key, so that the next start doesn't add it again.</summary>
    private async Task KeepOutAsync(string? key, CancellationToken ct)
    {
        if (key is not null && !await db.RemovedSeedFoods.AnyAsync(r => r.Key == key, ct))
        {
            db.RemovedSeedFoods.Add(new RemovedSeedFood { Key = key });
        }
    }

    private async Task SaveAsync(string action, FoodItem food, CancellationToken ct)
    {
        try
        {
            // Saves the change to the food together with the line in the audit trail.
            await audit.WriteAsync(action, food.Name, food.Barcode, ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_FoodItems_Barcode_Shared" })
        {
            throw new ValidationException("Another shared food already has that barcode.");
        }
    }

    private void Set(FoodItem food, SharedFoodInput input)
    {
        static decimal Required(decimal? value) => value ?? throw new ValidationException("Enter the energy, protein, carbs and fat.");
        var per100 = new Per100g(Required(input.Kcal), Required(input.Protein), Required(input.Carbs), Required(input.Fat), input.Fiber, input.SaturatedFat);
        var (name, barcode) = FoodItemService.CheckManual(input.Name, input.Barcode, per100, input.ServingGrams, input.Unit, input.Category);
        if (input.PieceGrams is <= 0 or > MaxPackGrams || input.PackGrams is <= 0 or > MaxPackGrams)
        {
            throw new ValidationException(new LocalText("A piece or a pack weighs up to {0} g.", MaxPackGrams));
        }

        // As the seeds store them: a letter from the other alphabet inside a word would hide the food from a search.
        food.Name = MixedScript.Normalize(name);
        food.NameBg = Optional(input.NameBg);
        food.Brand = Optional(input.Brand);
        food.Barcode = barcode;
        food.Category = input.Category;
        food.Unit = input.Unit;
        food.KcalPer100g = per100.Kcal;
        food.ProteinPer100g = per100.Protein;
        food.CarbsPer100g = per100.Carbs;
        food.FatPer100g = per100.Fat;
        food.FiberPer100g = per100.Fiber;
        food.SaturatedFatPer100g = per100.SaturatedFat;
        food.DefaultServingGrams = input.ServingGrams;
        food.PieceGrams = input.PieceGrams;
        food.PackGrams = input.PackGrams;
        food.ValuesEstimated = input.Estimated;
        food.Unnamed = false;
        food.EditedAt = time.GetUtcNow();
    }

    private static string? Optional(string? text)
    {
        var clean = text?.Trim();
        return clean switch
        {
            null or "" => null,
            { Length: > MaxTextLength } => throw new ValidationException("Name must be 1 to 200 characters."),
            _ => MixedScript.Normalize(clean),
        };
    }
}
