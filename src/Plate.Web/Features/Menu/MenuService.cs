using Plate.Core.Analysis;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Web.Data;
using Plate.Web.Features.Food;
using Plate.Web.Features.Localization;
using Plate.Web.Features.Profile;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Features.Menu;

/// <summary>The sample menu page.</summary>
/// <param name="Menu">Null, like <paramref name="Target"/>, until there is a calorie target for today.</param>
/// <param name="Number">Which of the menus this is; the next one has other foods.</param>
/// <param name="Without">The categories left out.</param>
public record MenuPage(Core.Analysis.Menu? Menu, MenuTarget? Target, int Number, IReadOnlyList<FoodCategory> Without);

/// <summary>A sample menu for today's calorie target (SPEC 14.9). The algorithm is <see cref="MenuPlanner"/>.</summary>
public class MenuService(AppDbContext db, NutritionTargets targets, ProfileService profiles)
{
    /// <summary>The categories a person can leave out.</summary>
    public static readonly FoodCategory[] Optional = [FoodCategory.Meat, FoodCategory.FishAndSeafood, FoodCategory.DairyAndEggs, FoodCategory.NutsAndSeeds];

    /// <param name="number">Null for today's menu, which is a different one every day.</param>
    public async Task<MenuPage> GetAsync(int? number, IEnumerable<FoodCategory> without, CancellationToken ct)
    {
        var today = await profiles.TodayAsync(ct);
        var shown = number ?? today.DayNumber;
        var leftOut = without.Intersect(Optional).ToList();
        if (await targets.ForTodayAsync(ct) is not { Kcal: { } kcal, Macros: { } macros })
        {
            return new MenuPage(null, null, shown, leftOut);
        }

        var target = MenuTarget.From(kcal, macros);
        return new MenuPage(MenuPlanner.Create(target, await FoodsAsync(ct), shown, leftOut), target, shown, leftOut);
    }

    /// <summary>The foods of the table with the values and the category they have in the database.</summary>
    private async Task<List<MenuFood>> FoodsAsync(CancellationToken ct)
    {
        var names = MenuFoodTable.Rows.Select(r => r.UsdaName).ToList();
        var stored = (await db.FoodItems.AsNoTracking()
                .Where(f => f.Source == FoodSource.Usda && f.OwnerUserId == null && names.Contains(f.Name))
                .OrderBy(f => f.Id)
                .ToListAsync(ct))
            .GroupBy(f => f.Name)
            .ToDictionary(g => g.Key, g => g.First());

        return MenuFoodTable.Rows
            .Where(r => stored.TryGetValue(r.UsdaName, out var f) && f.Category is not null)
            .Select(r => (Row: r, Food: stored[r.UsdaName]))
            .Select(x => new MenuFood(
                x.Food.Id,
                Localizer.IsBulgarian ? x.Row.NameBg : x.Row.Name,
                x.Food.Category!.Value,
                new Per100g(x.Food.KcalPer100g, x.Food.ProteinPer100g, x.Food.CarbsPer100g, x.Food.FatPer100g),
                x.Row.Meals,
                x.Row.PortionGrams,
                x.Row.MaxPortions))
            .ToList();
    }
}
