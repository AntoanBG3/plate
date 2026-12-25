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
/// The account's own foods typed in by hand (SPEC 7, Your foods): adding one without logging it, changing and deleting it. Shared
/// foods are used by other accounts too and recipes have their own screen, so neither can be reached from here.
/// </summary>
public class OwnFoodService(AppDbContext db, ICurrentUser currentUser, FoodItemService foods)
{
    /// <summary>All of them by name, in the alphabet of the user's language.</summary>
    public async Task<List<FoodItem>> ListAsync(CancellationToken ct) =>
        (await Own().AsNoTracking().ToListAsync(ct))
            .OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(f => f.Id)
            .ToList();

    /// <summary>One of the account's own foods, or not found.</summary>
    public async Task<FoodItem> GetAsync(int id, CancellationToken ct) =>
        await Own().SingleOrDefaultAsync(f => f.Id == id, ct) ?? throw new NotFoundException("Food not found.");

    /// <summary>Adds a food only this account sees.</summary>
    public Task<FoodItem> AddAsync(OwnFoodInput input, CancellationToken ct) =>
        foods.CreateManualAsync(input.Name, input.Barcode, Per100(input), input.ServingGrams, share: false, ct, input.Unit, input.Category);

    /// <summary>
    /// Changes the food for later entries. What is already logged keeps the name, amount, totals and raw or cooked label
    /// it was logged with, and saved meals and recipes that contain it stay as they are too.
    /// </summary>
    public async Task<FoodItem> UpdateAsync(int id, OwnFoodInput input, CancellationToken ct)
    {
        var food = await GetAsync(id, ct);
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

        food.Name = name;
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
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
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

    /// <summary>Deletes the food; the foreign keys are set to null, so entries, saved meals and recipes stay as they are.</summary>
    public async Task DeleteAsync(int id, CancellationToken ct)
    {
        var food = await GetAsync(id, ct);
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
    /// get what it says now, so past days don't change. Saved together with the change to the food.
    /// </summary>
    internal static async Task KeepLabelsAsync(AppDbContext db, FoodItem food, CancellationToken ct)
    {
        var label = FoodStates.FromName(food.Name, food.NameBg) switch
        {
            FoodState.Raw => "raw",
            FoodState.Cooked => "cooked",
            _ => FoodLogEntry.NoStatus,
        };
        // Deleted entries too: Undo can bring them back. Only SoftDelete is ignored so the owner filter stays active.
        await db.FoodLog
            .IgnoreQueryFilters([AppDbContext.SoftDeleteFilter])
            .Where(e => e.FoodItemId == food.Id && e.Status == null)
            .ExecuteUpdateAsync(u => u.SetProperty(e => e.Status, label), ct);
        await db.SavedMealItems.Where(i => i.FoodItemId == food.Id && i.Status == null)
            .ExecuteUpdateAsync(u => u.SetProperty(i => i.Status, label), ct);
    }

    private IQueryable<FoodItem> Own()
    {
        var userId = currentUser.UserId ?? throw new InvalidOperationException("No signed-in user.");
        return db.FoodItems.Where(f => f.OwnerUserId == userId && f.Source == FoodSource.Manual);
    }

    /// <summary>The values per 100 g or ml. An empty required one is an error, never zero.</summary>
    private static Per100g Per100(OwnFoodInput input)
    {
        static decimal Required(decimal? value) => value ?? throw new ValidationException("Enter the energy, protein, carbs and fat.");
        return new Per100g(Required(input.Kcal), Required(input.Protein), Required(input.Carbs), Required(input.Fat), input.Fiber, input.SaturatedFat);
    }
}
