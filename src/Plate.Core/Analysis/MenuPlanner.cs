using Plate.Core.Domain;
using Plate.Core.Nutrition;

namespace Plate.Core.Analysis;

/// <summary>A food the menu can use.</summary>
/// <param name="Meals">The meals it suits.</param>
/// <param name="PortionGrams">One portion; the menu takes whole portions only.</param>
/// <param name="MaxPortions">The most portions of it in one meal.</param>
public record MenuFood(int Id, string Name, FoodCategory Category, Per100g Per100, IReadOnlyList<Meal> Meals, decimal PortionGrams, int MaxPortions);

/// <summary>The day the menu has to come close to.</summary>
public record MenuTarget(decimal Kcal, decimal ProteinG, decimal CarbsG, decimal FatG)
{
    /// <summary>From the day's targets (SPEC 5.6): the protein aim, the middle of the fat range, and carbs for the calories left.</summary>
    public static MenuTarget From(int kcal, MacroTarget macros)
    {
        var fat = (macros.FatMinG + macros.FatMaxG) / 2m;
        return new MenuTarget(kcal, macros.ProteinAimG, Math.Max(0, (kcal - 4 * macros.ProteinAimG - 9 * fat) / 4m), fat);
    }
}

/// <summary>A food in a meal and how many portions of it.</summary>
public record MenuItem(MenuFood Food, int Portions)
{
    /// <summary>The portions together, in grams.</summary>
    public decimal Grams => Food.PortionGrams * Portions;
    /// <summary>The calories and macros of the portions together.</summary>
    public Totals Totals => FoodMath.For(Food.Per100, Grams);
}

/// <summary>One meal of the menu and what is in it.</summary>
public record MenuMeal(Meal Meal, IReadOnlyList<MenuItem> Items)
{
    /// <summary>The calories and macros of the meal.</summary>
    public Totals Totals => Items.Aggregate(Totals.Zero, (sum, i) => sum.Add(i.Totals));
}

/// <summary>The finished menu for one day.</summary>
/// <param name="Meals">In the order they are eaten.</param>
public record Menu(IReadOnlyList<MenuMeal> Meals)
{
    /// <summary>The calories and macros of the day.</summary>
    public Totals Totals => Meals.Aggregate(Totals.Zero, (sum, m) => sum.Add(m.Totals));
}

/// <summary>
/// A sample menu for one day by a greedy algorithm (SPEC 14.9). First every meal gets one portion of each group of foods
/// it must have. Then every step adds the portion that brings the day closest to the target, until no portion brings it
/// closer. It is fast and easy to follow, but it never takes a portion back, so a poor first choice stays, such as lentils
/// at both main meals on a day with a high protein target. That is why several menus are made, each from other foods, and
/// the closest one is taken. The result is close to the target and not always the closest possible.
/// </summary>
public static class MenuPlanner
{
    /// <summary>How many menus are made to choose from.</summary>
    public const int Attempts = 40;
    /// <summary>How many foods of each category are offered for one meal; which ones depends on the menu's number.</summary>
    public const int FoodsPerCategory = 3;
    /// <summary>How many different foods of a category a meal can have, such as rice and bread. The main dish and the fat are always one.</summary>
    public const int FoodsOfAKindPerMeal = 2;
    /// <summary>How far over its share of the day's calories a meal can go.</summary>
    public const decimal MealTolerance = 1.1m;

    internal static readonly FoodCategory[] Main = [FoodCategory.Meat, FoodCategory.FishAndSeafood, FoodCategory.Legumes];

    /// <summary>The meals of the day, each with its share of the calories and the groups it needs one food of.</summary>
    internal static readonly (Meal Meal, decimal Share, FoodCategory[][] MustHave)[] Plan =
    [
        (Meal.Breakfast, 0.25m, [[FoodCategory.BreadAndGrains], [FoodCategory.DairyAndEggs]]),
        (Meal.Lunch, 0.35m, [Main, [FoodCategory.BreadAndGrains], [FoodCategory.Vegetables]]),
        (Meal.Snack, 0.10m, [[FoodCategory.Fruit]]),
        (Meal.Dinner, 0.30m, [Main, [FoodCategory.BreadAndGrains], [FoodCategory.Vegetables]]),
    ];

    /// <param name="number">Another number picks other foods; the same one always gives the same menu.</param>
    /// <param name="without">Categories left out, for example meat or nuts.</param>
    /// <param name="attempts">How many menus to choose from; one shows what the algorithm does by itself.</param>
    public static Menu Create(MenuTarget target, IEnumerable<MenuFood> foods, int number = 0, IReadOnlyCollection<FoodCategory>? without = null, int attempts = Attempts)
    {
        var random = new Random(number);
        var allowed = foods.Where(f => without is null || !without.Contains(f.Category)).ToList();
        // The random numbers go on from one attempt to the next, so each one is offered other foods.
        return Enumerable.Range(0, attempts)
            .Select(_ => Attempt(target, allowed, random))
            .MinBy(menu => Distance(menu.Totals, target))!;
    }

    /// <summary>One menu by the greedy algorithm. The random numbers decide which foods it can be made of.</summary>
    private static Menu Attempt(MenuTarget target, List<MenuFood> allowed, Random random)
    {
        var day = new List<Portion>();

        // 1. What each meal must have. The first of the shuffled foods is taken and not the best one: otherwise most menus
        // would have the same dishes.
        var offered = new List<Portion>();
        foreach (var (meal, _, mustHave) in Plan)
        {
            var suitable = allowed.Where(f => f.Meals.Contains(meal)).OrderBy(_ => random.Next()).ToList();
            foreach (var group in mustHave)
            {
                if (suitable.FirstOrDefault(f => group.Contains(f.Category) && day.All(p => p.Food != f)) is { } food)
                {
                    day.Add(new Portion(meal, food));
                }
            }

            offered.AddRange(suitable.GroupBy(f => f.Category).SelectMany(c => c.Take(FoodsPerCategory)).Select(f => new Portion(meal, f)));
        }

        // 2. The best portion again and again, while it brings the day closer to the target.
        var total = Sum(day);
        while (offered.Where(p => Fits(p, day, target)).MinBy(p => Distance(total.Add(p.Totals), target)) is { } best
               && Distance(total.Add(best.Totals), target) < Distance(total, target))
        {
            day.Add(best);
            total = total.Add(best.Totals);
        }

        return new Menu(Plan.Select(p => new MenuMeal(p.Meal, day
            .Where(x => x.Meal == p.Meal)
            .GroupBy(x => x.Food)
            .Select(x => new MenuItem(x.Key, x.Count()))
            .ToList())).ToList());
    }

    /// <summary>
    /// How far a day is from the target: the differences as shares of the target, added up. The calories count twice,
    /// because the menu is made for them first.
    /// </summary>
    public static decimal Distance(Totals day, MenuTarget target)
    {
        static decimal Share(decimal value, decimal target) => target <= 0 ? 0 : Math.Abs(target - value) / target;
        return 2 * Share(day.Kcal, target.Kcal) + Share(day.ProteinG, target.ProteinG) + Share(day.CarbsG, target.CarbsG) + Share(day.FatG, target.FatG);
    }

    /// <summary>
    /// Whether another portion can be added: the food isn't in another meal of the day and has portions left, the meal
    /// doesn't get a second main dish or a third food of one kind, and its calories stay about its share of the day.
    /// </summary>
    private static bool Fits(Portion portion, List<Portion> day, MenuTarget target)
    {
        // One pass and no lists on the way: every step asks this about each portion on offer, thousands of times for a menu.
        var portions = 0;
        var kcal = portion.Totals.Kcal;
        List<MenuFood>? othersLikeIt = null;
        foreach (var p in day)
        {
            var sameFood = p.Food == portion.Food;
            if (p.Meal != portion.Meal)
            {
                if (sameFood)
                {
                    return false;
                }

                continue;
            }

            kcal += p.Totals.Kcal;
            if (sameFood)
            {
                portions++;
            }
            else if (GroupOf(p.Food) == GroupOf(portion.Food) && othersLikeIt?.Contains(p.Food) != true)
            {
                (othersLikeIt ??= []).Add(p.Food);
            }
        }

        var share = Plan.First(p => p.Meal == portion.Meal).Share;
        return portions < portion.Food.MaxPortions
               && (othersLikeIt?.Count ?? 0) < MostOfAKind(portion.Food.Category)
               && kcal <= target.Kcal * share * MealTolerance;
    }

    /// <summary>How many different foods of a group a meal can have.</summary>
    internal static int MostOfAKind(FoodCategory group) => Main.Contains(group) || group == FoodCategory.FatsAndOils ? 1 : FoodsOfAKindPerMeal;

    /// <summary>Meat, fish and legumes are one group: the main dish.</summary>
    internal static FoodCategory GroupOf(MenuFood food) => Main.Contains(food.Category) ? Main[0] : food.Category;

    private static Totals Sum(IEnumerable<Portion> portions) => portions.Aggregate(Totals.Zero, (sum, p) => sum.Add(p.Totals));

    /// <summary>One portion of a food in one meal.</summary>
    private sealed record Portion(Meal Meal, MenuFood Food)
    {
        public Totals Totals { get; } = FoodMath.For(Food.Per100, Food.PortionGrams);
    }
}
