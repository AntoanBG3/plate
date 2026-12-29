using Microsoft.EntityFrameworkCore;
using Npgsql;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Web.Data;

namespace Plate.Web.Features.Food;

/// <summary>A food as typed in the form of Your foods; null is a field left empty.</summary>
public record OwnFoodInput(string? Name, string? Barcode, FoodCategory? Category, FoodUnit Unit,
    decimal? Kcal, decimal? Protein, decimal? Carbs, decimal? Fat, decimal? SaturatedFat, decimal? Fiber, decimal? ServingGrams)
{
    /// <summary>The form filled in with a food's values.</summary>
    public static OwnFoodInput From(FoodItem food) => new(food.Name, food.Barcode, food.Category, food.Unit,
        food.KcalPer100g, food.ProteinPer100g, food.CarbsPer100g, food.FatPer100g, food.SaturatedFatPer100g, food.FiberPer100g, food.DefaultServingGrams);
}

/// <summary>
/// The account's own foods typed in by hand (SPEC 7, Your foods): adding one without logging it, changing and deleting it. The
/// ones it shares are here too, but a change to those goes through <see cref="SharedFoodService"/>, and they are unshared
/// instead of deleted. Other accounts' foods and recipes, which have their own screen, can't be reached from here.
/// </summary>
public class OwnFoodService(AppDbContext db, ICurrentUser currentUser, FoodItemService foods, SharedFoodService shared)
{
    /// <summary>All of them by name, in the alphabet of the user's language.</summary>
    public async Task<List<FoodItem>> ListAsync(CancellationToken ct) =>
        (await Added().AsNoTracking().ToListAsync(ct))
            .OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(f => f.Id)
            .ToList();

    /// <summary>One of the account's own foods, shared or not, or not found.</summary>
    public async Task<FoodItem> GetAsync(int id, CancellationToken ct) =>
        await Added().SingleOrDefaultAsync(f => f.Id == id, ct) ?? throw new NotFoundException("Food not found.");

    /// <summary>
    /// The shared food to make a private copy of ("Fix it for me only"), and the private food the account already has with
    /// its barcode, if any. Someone else's private food is not found.
    /// </summary>
    public async Task<(FoodItem Food, FoodItem? Own)> ToCopyAsync(int id, CancellationToken ct)
    {
        var food = await db.FoodItems.AsNoTracking().SingleOrDefaultAsync(f => f.Id == id && f.OwnerUserId == null, ct)
            ?? throw new NotFoundException("Food not found.");
        var own = food.Barcode is { } barcode
            ? await Added().AsNoTracking().SingleOrDefaultAsync(f => f.OwnerUserId != null && f.Barcode == barcode, ct)
            : null;
        return (food, own);
    }

    /// <summary>
    /// Adds a food only this account sees. As a copy of a shared one it also takes over the words that mean that food for
    /// this account (SPEC 6.1, usual foods); its Recent rows and past entries stay with the shared one.
    /// </summary>
    public async Task<FoodItem> AddAsync(OwnFoodInput input, CancellationToken ct, int? copyOf = null)
    {
        await using var transaction = copyOf is not null && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(ct)
            : null;
        var food = await foods.CreateManualAsync(input.Name, input.Barcode, Per100(input), input.ServingGrams, share: false, ct, input.Unit, input.Category);
        if (copyOf is { } sharedId)
        {
            await db.UsualFoods.Where(u => u.FoodItemId == sharedId && db.FoodItems.Any(f => f.Id == sharedId && f.OwnerUserId == null))
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.FoodItemId, food.Id), ct);
        }

        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }

        return food;
    }

    /// <summary>
    /// Changes the food for later entries. What is already logged keeps the name, amount, totals and raw or cooked label
    /// it was logged with, and saved meals and recipes that contain it stay as they are too. A shared food changes for
    /// everyone and keeps its barcode, which is how the others find it: one sent with the form is ignored.
    /// </summary>
    public async Task<FoodItem> UpdateAsync(int id, OwnFoodInput input, CancellationToken ct)
    {
        var food = await GetAsync(id, ct);
        if (food.OwnerUserId is null)
        {
            var userId = UserId;
            return await shared.ChangeAsync(id, f => f.Source == FoodSource.Manual && f.AddedByUserId == userId, f => ChangeShared(f, input), ct);
        }

        var per100 = Per100(input);
        var (name, barcode) = FoodItemService.CheckManual(input.Name, input.Barcode, per100, input.ServingGrams, input.Unit, input.Category);
        var freezeStatus = FoodStates.FromName(name, food.NameBg) != FoodStates.FromName(food.Name, food.NameBg);

        await using var transaction = freezeStatus && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(ct)
            : null;
        if (freezeStatus)
        {
            await KeepLabelsAsync(db, food, ct);
        }

        food.Barcode = barcode;
        Apply(food, name, per100, input);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation())
        {
            // One account can't have two foods with the same barcode (IX_FoodItems_Owner_Barcode).
            throw new ValidationException("You already have a food with that barcode.");
        }

        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }

        return food;
    }

    /// <summary>Checks the form and puts it on a shared food, all but the barcode.</summary>
    internal static void ChangeShared(FoodItem food, OwnFoodInput input)
    {
        var per100 = Per100(input);
        var (name, _) = FoodItemService.CheckManual(input.Name, null, per100, input.ServingGrams, input.Unit, input.Category);
        Apply(food, name, per100, input);
    }

    /// <summary>Checked values on the food, rounded as the columns hold them, so the same form sent again changes nothing.</summary>
    private static void Apply(FoodItem food, string name, Per100g per100, OwnFoodInput input)
    {
        static decimal Round(decimal value, int decimals = 2) => Math.Round(value, decimals, MidpointRounding.AwayFromZero);
        food.Name = name;
        food.Category = input.Category;
        food.Unit = input.Unit;
        food.KcalPer100g = Round(per100.Kcal);
        food.ProteinPer100g = Round(per100.Protein);
        food.CarbsPer100g = Round(per100.Carbs);
        food.FatPer100g = Round(per100.Fat);
        food.FiberPer100g = per100.Fiber is { } fiber ? Round(fiber) : null;
        food.SaturatedFatPer100g = per100.SaturatedFat is { } saturated ? Round(saturated) : null;
        food.DefaultServingGrams = input.ServingGrams is { } serving ? Round(serving, 1) : null;
    }

    /// <summary>Stops sharing a food this account added: it stays in Your foods, and the others no longer find it.</summary>
    public Task StopSharingAsync(int id, CancellationToken ct) => shared.UnshareAsync(id, UserId, ct);

    /// <summary>
    /// Deletes a private food; the foreign keys are set to null, so entries, saved meals and recipes stay as they are. A
    /// shared one isn't found here: others may have logged it.
    /// </summary>
    public async Task DeleteAsync(int id, CancellationToken ct)
    {
        var food = await Added().SingleOrDefaultAsync(f => f.Id == id && f.OwnerUserId != null, ct) ?? throw new NotFoundException("Food not found.");
        var freezeStatus = FoodStates.FromName(food.Name, food.NameBg) != FoodState.NotApplicable;

        await using var transaction = freezeStatus && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(ct)
            : null;
        if (freezeStatus)
        {
            await KeepLabelsAsync(db, food, ct);
        }

        db.FoodItems.Remove(food);
        await db.SaveChangesAsync(ct);

        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }
    }

    /// <summary>
    /// Entries and saved meals without a status of their own show raw or cooked from the food's name. Before that name changes or goes, they
    /// get what it says now, so past days don't change. Saved together with the change to the food. Only this account's: a
    /// shared food's go through <see cref="SharedFoodService"/>.
    /// </summary>
    internal static async Task KeepLabelsAsync(AppDbContext db, FoodItem food, CancellationToken ct)
    {
        var label = KeptLabel(FoodStates.FromName(food.Name, food.NameBg));
        // Deleted entries too: Undo can bring them back. Only SoftDelete is ignored so the owner filter stays active.
        await db.FoodLog
            .IgnoreQueryFilters([AppDbContext.SoftDeleteFilter])
            .Where(e => e.FoodItemId == food.Id && e.Status == null)
            .ExecuteUpdateAsync(u => u.SetProperty(e => e.Status, label), ct);
        await db.SavedMealItems.Where(i => i.FoodItemId == food.Id && i.Status == null)
            .ExecuteUpdateAsync(u => u.SetProperty(i => i.Status, label), ct);
    }

    /// <summary>What an entry stores to go on showing this state, whatever its food is called later.</summary>
    internal static string KeptLabel(FoodState state) => state switch
    {
        FoodState.Raw => "raw",
        FoodState.Cooked => "cooked",
        _ => FoodLogEntry.NoStatus,
    };

    private string UserId => currentUser.UserId ?? throw new InvalidOperationException("No signed-in user.");

    /// <summary>The account's private foods and the ones it shares.</summary>
    private IQueryable<FoodItem> Added()
    {
        var userId = UserId;
        return db.FoodItems.Where(f => f.Source == FoodSource.Manual && (f.OwnerUserId == userId || (f.OwnerUserId == null && f.AddedByUserId == userId)));
    }

    /// <summary>The values per 100 g or ml. An empty required one is an error, never zero.</summary>
    private static Per100g Per100(OwnFoodInput input)
    {
        static decimal Required(decimal? value) => value ?? throw new ValidationException("Enter the energy, protein, carbs and fat.");
        return new Per100g(Required(input.Kcal), Required(input.Protein), Required(input.Carbs), Required(input.Fat), input.Fiber, input.SaturatedFat);
    }
}
