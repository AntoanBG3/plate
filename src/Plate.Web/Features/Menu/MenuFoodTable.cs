using System.Globalization;
using Plate.Core.Domain;
using Plate.Web.Data.Seed;

namespace Plate.Web.Features.Menu;

/// <summary>One row of menu-foods.csv: a plain food for the sample menu and how it is eaten.</summary>
/// <param name="UsdaName">The shared USDA food its values and category come from.</param>
public record MenuFoodRow(string Name, string NameBg, string UsdaName, IReadOnlyList<Meal> Meals, int PortionGrams, int MaxPortions);

/// <summary>
/// The foods the sample menu picks from (SPEC 14.9). They are data (Data/Seed/menu-foods.csv), so adding a food is
/// adding a line. The column meals has a letter for each meal it suits: B, L, D, S.
/// </summary>
public static class MenuFoodTable
{
    /// <summary>Where the table is next to the running app.</summary>
    public static readonly string DefaultPath = Path.Combine(AppContext.BaseDirectory, "Data", "Seed", "menu-foods.csv");

    private static readonly Lazy<IReadOnlyList<MenuFoodRow>> Table = new(() => Load(DefaultPath));

    /// <summary>The foods of the table, read once.</summary>
    public static IReadOnlyList<MenuFoodRow> Rows => Table.Value;

    /// <summary>Reads the table from a file.</summary>
    private static IReadOnlyList<MenuFoodRow> Load(string path) =>
        File.ReadLines(path).Skip(1).Where(line => line.Trim().Length > 0).Select(UsdaSeed.ParseCsvLine)
            .Select(f => new MenuFoodRow(f[0], f[1], f[2], f[3].Select(MealOf).ToList(),
                int.Parse(f[4], CultureInfo.InvariantCulture), int.Parse(f[5], CultureInfo.InvariantCulture)))
            .ToList();

    private static Meal MealOf(char letter) => letter switch
    {
        'B' => Meal.Breakfast,
        'L' => Meal.Lunch,
        'D' => Meal.Dinner,
        'S' => Meal.Snack,
        _ => throw new FormatException($"menu-foods.csv: \"{letter}\" is not a meal; use B, L, D or S."),
    };
}
