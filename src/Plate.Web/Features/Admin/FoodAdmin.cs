using System.Linq.Expressions;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Web.Data;
using Plate.Web.Data.Seed;
using Plate.Web.Features.Food;

namespace Plate.Web.Features.Admin;

/// <param name="ChangedAt">When it was last changed, as far as the audit log goes back; null when it has nothing.</param>
public record SharedFoodRow(FoodItem Food, DateTimeOffset? ChangedAt);

/// <param name="Accounts">How many accounts have it in their log now, and in how many entries. Counts only: the admin area
/// doesn't browse food logs (SPEC 12).</param>
public record SharedFoodDetail(FoodItem Food, int Accounts, int Entries);

/// <summary>
/// Shared foods in the admin area (SPEC 12, Foods): those typed in by hand and the products cached from Open Food Facts. USDA and
/// reference foods are corrected in the seed files, and so are the products of bg-foods.csv, since a start can put back parts
/// of them.
/// </summary>
public class FoodAdmin(AppDbContext db, SharedFoodService shared, IConfiguration config, IWebHostEnvironment environment)
{
    public const int Recent = 20, MaxFound = 50;

    /// <summary>Foods whose name or barcode has the text, or the latest ones typed in by hand when there is none.</summary>
    public async Task<List<SharedFoodRow>> ListAsync(string? query, CancellationToken ct)
    {
        var foods = db.FoodItems.AsNoTracking();
        if (string.IsNullOrWhiteSpace(query))
        {
            foods = foods.Where(f => f.OwnerUserId == null && f.Source == FoodSource.Manual).OrderByDescending(f => f.Id).Take(Recent);
        }
        else
        {
            var text = "%" + query.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            var digits = Barcodes.Normalize(query);
            var code = digits.Length > 0 && digits.All(char.IsAsciiDigit) ? digits : null;
            foods = foods.Where(Editable())
                .Where(f => EF.Functions.ILike(f.Name, text, "\\") || EF.Functions.ILike(f.NameBg!, text, "\\") || (code != null && f.Barcode!.Contains(code)))
                .OrderBy(f => f.Source == FoodSource.Manual ? 0 : 1).ThenBy(f => f.Name.Length).ThenBy(f => f.Id).Take(MaxFound);
        }

        var found = await foods.ToListAsync(ct);
        var corrected = await SharedFoodService.CorrectedAsync(db, found, ct);
        return found.Select(f => new SharedFoodRow(f, corrected.TryGetValue(f.Id, out var at) ? at : null)).ToList();
    }

    public async Task<SharedFoodDetail> GetAsync(int id, CancellationToken ct)
    {
        var food = await db.FoodItems.AsNoTracking().Where(Editable()).SingleOrDefaultAsync(f => f.Id == id, ct) ?? throw new NotFoundException("Food not found.");
        // Every account's entries, on purpose, but only counted.
        var entries = db.FoodLog.IgnoreQueryFilters([AppDbContext.OwnerFilter]).Where(e => e.FoodItemId == id);
        return new SharedFoodDetail(food, await entries.Select(e => e.UserId).Distinct().CountAsync(ct), await entries.CountAsync(ct));
    }

    /// <summary>The food attached to a report when it has a page here.</summary>
    /// <param name="context">The report's stored context; its food is the "foodItem" snapshot of FeedbackSnapshots.</param>
    public async Task<int?> AttachedAsync(JsonNode? context, CancellationToken ct)
    {
        var about = context?["about"] as JsonObject;
        return about?["kind"]?.ToString() == "foodItem" && about["id"] is JsonValue value && value.TryGetValue(out int id)
            && await HasPageAsync(id, ct) ? id : null;
    }

    /// <summary>Whether a food has a page here: it is shared, and not one of the seed files'.</summary>
    public Task<bool> HasPageAsync(int id, CancellationToken ct) => db.FoodItems.Where(Editable()).AnyAsync(f => f.Id == id, ct);

    /// <summary>Those of the foods that have a page here, by id with their names.</summary>
    public async Task<Dictionary<int, string>> PagesAsync(IEnumerable<int> ids, CancellationToken ct)
    {
        var asked = ids.Distinct().ToList();
        return asked.Count == 0 ? [] : await db.FoodItems.Where(Editable()).Where(f => asked.Contains(f.Id)).ToDictionaryAsync(f => f.Id, f => f.Name, ct);
    }

    public Task UpdateAsync(int id, OwnFoodInput input, string? nameBg, string? brand, CancellationToken ct) =>
        shared.ChangeAsync(id, Editable(), food =>
        {
            var (bulgarian, maker, name) = (Optional(nameBg), Optional(brand), food.Name);
            OwnFoodService.ChangeShared(food, input);
            food.NameBg = bulgarian;
            food.Brand = maker;
            // A product named here is no longer waiting for the first user to name it.
            food.Unnamed &= food.Name == name;
        }, ct);

    public Task RemoveAsync(int id, CancellationToken ct) => shared.RemoveAsync(id, Editable(), ct);

    private Expression<Func<FoodItem, bool>> Editable()
    {
        var seeded = SeededBarcodes();
        return f => f.OwnerUserId == null && (f.Source == FoodSource.Manual || (f.Source == FoodSource.OpenFoodFacts && !seeded.Contains(f.Barcode)));
    }

    /// <summary>
    /// Products a start can change or add again: the files' own and the retired ones. Read when needed, since a developer
    /// looks here now and then and nine thousand codes would otherwise stay in memory.
    /// </summary>
    private List<string?> SeededBarcodes()
    {
        var files = new[] { BgFoodSeed.DefaultPath, BgFoodSeed.DishesPath(config, environment.ContentRootPath) }.OfType<string>();
        return [.. files.SelectMany(BgFoodSeed.ProductBarcodes), .. DataFixups.RetiredBarcodes()];
    }

    private static string? Optional(string? text) => text?.Trim() switch
    {
        null or "" => null,
        { Length: > 200 } => throw new ValidationException("Name must be 1 to 200 characters."),
        var trimmed => trimmed,
    };
}
