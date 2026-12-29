using System.Globalization;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Web.Data;
using Plate.Web.Features.Admin;

namespace Plate.Web.Features.Food;

/// <summary>
/// Changes to a food every account uses (SPEC 7, Your foods; SPEC 12, Foods): a correction, "Stop sharing" and removing it. What
/// other accounts logged must look the same afterwards, so this is the one place that writes their rows: each such
/// statement ignores the query filters on purpose, and all of a change is one transaction. Who may make it is up to the
/// caller, which passes the foods it may reach.
/// </summary>
public class SharedFoodService(AppDbContext db, AdminAuditLog audit)
{
    /// <summary>The food in the audit log's Target. A shared food's barcode never changes, so it also finds its earlier rows.</summary>
    public static string AuditTarget(FoodItem food) => food.Barcode is null ? $"#{food.Id}" : $"#{food.Id} {food.Barcode}";

    private static readonly string[] Corrections = [AuditActions.SharedFoodChange, AuditActions.BarcodeRefresh];

    /// <summary>When each of these foods was last corrected, by id, as far as the audit log goes back (a year).</summary>
    public static async Task<Dictionary<int, DateTimeOffset>> CorrectedAsync(AppDbContext db, IReadOnlyCollection<FoodItem> foods, CancellationToken ct)
    {
        if (foods.Count == 0)
        {
            return [];
        }

        // `admin refresh-barcode` writes the barcode alone as its target.
        var targets = foods.Select(AuditTarget).Concat(foods.Select(f => f.Barcode).OfType<string>()).ToList();
        var at = await db.AdminAudit.Where(a => Corrections.Contains(a.Action) && targets.Contains(a.Target!))
            .GroupBy(a => a.Target!).Select(g => new { g.Key, At = g.Max(a => a.At) }).ToDictionaryAsync(g => g.Key, g => g.At, ct);
        return foods.Select(f => (f.Id, At: new[] { AuditTarget(f), f.Barcode ?? "" }.Where(at.ContainsKey).Select(t => (DateTimeOffset?)at[t]).Max()))
            .Where(f => f.At is not null).ToDictionary(f => f.Id, f => f.At!.Value);
    }

    /// <summary>
    /// Changes the food for everyone's later entries. What is logged keeps its name, amount, values and raw or cooked label.
    /// </summary>
    /// <param name="allowed">The shared foods the caller may change; any other is not found.</param>
    /// <param name="change">Checks the new values and puts them on the food.</param>
    public async Task<FoodItem> ChangeAsync(int id, Expression<Func<FoodItem, bool>> allowed, Action<FoodItem> change, CancellationToken ct)
    {
        await using var transaction = await BeginAsync(ct);
        var food = await LockAsync(id, allowed, ct);
        var state = FoodStates.FromName(food.Name, food.NameBg);
        change(food);
        if (Changed(food) is not { } before)
        {
            return food;
        }

        if (FoodStates.FromName(food.Name, food.NameBg) != state)
        {
            await KeepEveryonesLabelsAsync(food.Id, state, ct);
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(AuditActions.SharedFoodChange, AuditTarget(food), before, ct);
        await CommitAsync(transaction, ct);
        return food;
    }

    /// <summary>
    /// Makes the food private to the account that added it. For the others it is then as if it had been deleted: what they
    /// logged stays, without a link to a food they can no longer see.
    /// </summary>
    public async Task UnshareAsync(int id, string addedBy, CancellationToken ct)
    {
        await using var transaction = await BeginAsync(ct);
        var food = await LockAsync(id, f => f.Source == FoodSource.Manual && f.AddedByUserId == addedBy, ct);
        var taken = new ValidationException("You already have a food with that barcode.");
        // The index refuses it too, but as a database error in the log, which is meant for bugs.
        if (food.Barcode is { } barcode && await db.FoodItems.IgnoreQueryFilters().AnyAsync(f => f.OwnerUserId == addedBy && f.Barcode == barcode, ct))
        {
            throw taken;
        }

        await KeepEveryonesLabelsAsync(food, ct);
        var before = Values(food);
        food.OwnerUserId = addedBy;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation())
        {
            // A private food with the barcode was saved after the check above (IX_FoodItems_Owner_Barcode).
            db.Entry(food).State = EntityState.Detached;
            throw taken;
        }

        await CutOthersLinksAsync(food.Id, addedBy, ct);
        await audit.WriteAsync(AuditActions.SharedFoodUnshare, AuditTarget(food), before, ct);
        await CommitAsync(transaction, ct);
    }

    /// <summary>Deletes the food for everyone. The foreign keys unlink what was logged and forget the usual foods.</summary>
    public async Task RemoveAsync(int id, Expression<Func<FoodItem, bool>> allowed, CancellationToken ct)
    {
        await using var transaction = await BeginAsync(ct);
        var food = await LockAsync(id, allowed, ct);
        await KeepEveryonesLabelsAsync(food, ct);
        var before = Values(food);
        db.FoodItems.Remove(food);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(AuditActions.SharedFoodRemove, AuditTarget(food), before, ct);
        await CommitAsync(transaction, ct);
    }

    /// <summary>
    /// The food as it is now, locked until the transaction ends. Two changes at once then follow each other, so labels are
    /// kept from the name that is really replaced and the audit log has the values that were. Not the stronger FOR UPDATE:
    /// whoever saves a recipe holds the row of FoodItemsVersion while its ingredients' foreign keys wait for this lock, and
    /// the change needs that row too.
    /// </summary>
    private async Task<FoodItem> LockAsync(int id, Expression<Func<FoodItem, bool>> allowed, CancellationToken ct)
    {
        var food = await db.FoodItems.FromSql($"""SELECT * FROM "FoodItems" WHERE "Id" = {id} FOR NO KEY UPDATE""")
            .Where(f => f.OwnerUserId == null).Where(allowed).SingleOrDefaultAsync(ct) ?? throw new NotFoundException("Food not found.");
        // A food this context had already read comes back as it was then.
        await db.Entry(food).ReloadAsync(ct);
        return food;
    }

    private Task KeepEveryonesLabelsAsync(FoodItem food, CancellationToken ct) =>
        FoodStates.FromName(food.Name, food.NameBg) is var state && state != FoodState.NotApplicable
            ? KeepEveryonesLabelsAsync(food.Id, state, ct)
            : Task.CompletedTask;

    /// <summary>
    /// <see cref="OwnFoodService.KeepLabelsAsync"/> for every account: entries and saved meals without a status of their
    /// own get what the food's name says now, before it changes or goes.
    /// </summary>
    private async Task KeepEveryonesLabelsAsync(int foodId, FoodState state, CancellationToken ct)
    {
        var label = OwnFoodService.KeptLabel(state);
        // Both filters are ignored on purpose. Owner: everyone's past days show this food's name. SoftDelete: Undo can
        // bring a deleted entry back.
        await db.FoodLog.IgnoreQueryFilters().Where(e => e.FoodItemId == foodId && e.Status == null)
            .ExecuteUpdateAsync(u => u.SetProperty(e => e.Status, label), ct);
        await db.SavedMealItems.IgnoreQueryFilters().Where(i => i.FoodItemId == foodId && i.Status == null)
            .ExecuteUpdateAsync(u => u.SetProperty(i => i.Status, label), ct);
    }

    /// <summary>What deleting the food would do to every account but <paramref name="ownerId"/>, whose private food it is now.</summary>
    private async Task CutOthersLinksAsync(int foodId, string ownerId, CancellationToken ct)
    {
        // The filters are ignored on purpose: these are the other accounts' rows, deleted entries included.
        await db.FoodLog.IgnoreQueryFilters().Where(e => e.FoodItemId == foodId && e.UserId != ownerId)
            .ExecuteUpdateAsync(u => u.SetProperty(e => e.FoodItemId, (int?)null), ct);
        await db.SavedMealItems.IgnoreQueryFilters().Where(i => i.FoodItemId == foodId && i.SavedMeal.UserId != ownerId)
            .ExecuteUpdateAsync(u => u.SetProperty(i => i.FoodItemId, (int?)null), ct);
        await db.RecipeIngredients.IgnoreQueryFilters().Where(i => i.FoodItemId == foodId && i.Recipe.FoodItem.OwnerUserId != ownerId)
            .ExecuteUpdateAsync(u => u.SetProperty(i => i.FoodItemId, (int?)null), ct);
        await db.LabelScans.IgnoreQueryFilters().Where(s => s.FoodItemId == foodId && s.UserId != ownerId)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.FoodItemId, (int?)null), ct);
        await db.UsualFoods.IgnoreQueryFilters().Where(x => x.FoodItemId == foodId && x.UserId != ownerId).ExecuteDeleteAsync(ct);
    }

    // Numbers first: the audit log's Detail holds 300 characters and cuts the rest.
    private static readonly (string Property, string Label)[] Described =
    [
        (nameof(FoodItem.KcalPer100g), "kcal"), (nameof(FoodItem.ProteinPer100g), "protein"), (nameof(FoodItem.CarbsPer100g), "carbs"),
        (nameof(FoodItem.FatPer100g), "fat"), (nameof(FoodItem.SaturatedFatPer100g), "saturated"), (nameof(FoodItem.FiberPer100g), "fiber"),
        (nameof(FoodItem.DefaultServingGrams), "serving"), (nameof(FoodItem.PieceGrams), "piece"), (nameof(FoodItem.PackGrams), "pack"), (nameof(FoodItem.Unit), "unit"), (nameof(FoodItem.Category), "category"),
        (nameof(FoodItem.Name), "name"), (nameof(FoodItem.NameBg), "Bulgarian name"), (nameof(FoodItem.Brand), "brand"),
    ];

    /// <summary>What the changed values were, for the audit log; null when nothing changed.</summary>
    private string? Changed(FoodItem food) => Was(food, changed: true);

    /// <summary>All of the food's values and names, for the audit log of a food that goes.</summary>
    private string Values(FoodItem food) => Was(food, changed: false)!;

    private string? Was(FoodItem food, bool changed)
    {
        var entry = db.Entry(food);
        entry.DetectChanges();
        var parts = Described.Select(d => (d.Label, Value: entry.Property(d.Property)))
            .Where(d => changed ? d.Value.IsModified : d.Value.OriginalValue is not null)
            .Select(d => d.Label + " " + d.Value.OriginalValue switch
            {
                null => "none",
                decimal number => number.ToString("0.##", CultureInfo.InvariantCulture),
                string text => $"\"{text}\"",
                var other => other.ToString(),
            }).ToList();
        return parts.Count == 0 ? null : "was " + string.Join(", ", parts);
    }

    /// <summary>A transaction of its own, or null inside the caller's.</summary>
    private async Task<Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction?> BeginAsync(CancellationToken ct) =>
        db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;

    private static Task CommitAsync(Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? transaction, CancellationToken ct) =>
        transaction?.CommitAsync(ct) ?? Task.CompletedTask;
}
