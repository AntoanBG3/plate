using Plate.Core.Domain;
using Plate.Core.Nutrition;

namespace Plate.Core.Analysis;

/// <summary>
/// The sample menu by dynamic programming, to compare with the greedy <see cref="MenuPlanner"/> (SPEC 14.9). It is the
/// knapsack problem with groups: every meal is a group of variants, and one variant is taken from each so that the day
/// comes closest to the target. The rules for a meal and the distance to the target are the same as the greedy ones.
///
/// A table keeps the totals that can be reached, with one way to reach each. The table of a meal is made kind of food by
/// kind of food. The tables of two meals are joined into one for half of the day, and the best pair of the two halves is
/// the menu. Ways to about the same total are one row, because everything after them would be the same: that is why the
/// tables stay small, while the possible menus of a day are trillions. "About the same" is within the step, so the result is the
/// best one up to that rounding: a smaller step comes closer and takes longer.
/// </summary>
public static class MenuOptimizer
{
    /// <summary>The usual step: totals within 4% of the target from each other are one row of a table.</summary>
    public const double Step = 0.04;

    /// <summary>
    /// Gives every food to one of the meals it suits, so that each meal has about as many of a kind to choose from, up to
    /// <see cref="MenuPlanner.FoodsPerCategory"/>. A food comes only once in a day, and this way the meals don't depend on
    /// each other: a table for the day would otherwise have to remember which foods are already used.
    /// </summary>
    /// <param name="number">Another number deals the foods differently.</param>
    public static List<MenuFood> Deal(IEnumerable<MenuFood> foods, int number)
    {
        var random = new Random(number);
        var dealt = new List<MenuFood>();
        foreach (var food in foods.OrderBy(_ => random.Next()))
        {
            int Has(Meal meal) => dealt.Count(f => f.Category == food.Category && f.Meals[0] == meal);
            var suitable = MenuPlanner.Plan.Select(p => p.Meal).Where(m => food.Meals.Contains(m) && Has(m) < MenuPlanner.FoodsPerCategory).ToList();
            if (suitable.Count > 0)
            {
                dealt.Add(food with { Meals = [suitable.MinBy(Has)] });
            }
        }

        return dealt;
    }

    /// <param name="foods">Each for one meal, as <see cref="Deal"/> gives them.</param>
    /// <param name="step">How close two totals are to be one row, as a share of the target.</param>
    public static Menu Create(MenuTarget target, IReadOnlyList<MenuFood> foods, double step = Step)
    {
        if (foods.Any(f => f.Meals.Count != 1))
        {
            throw new ArgumentException("Every food has to be for one meal.", nameof(foods));
        }

        var meals = MenuPlanner.Plan
            .Select(p => MealTable(target, foods.Where(f => f.Meals[0] == p.Meal).ToList(), p.Share, p.MustHave, step))
            .ToList();
        var half = meals.Count / 2;
        var items = BestPair(
            meals.Take(half).Aggregate((sofar, meal) => Join(sofar, meal, double.MaxValue, step)),
            meals.Skip(half).Aggregate((sofar, meal) => Join(sofar, meal, double.MaxValue, step)),
            Shares.Of(new Totals(target.Kcal, target.ProteinG, target.CarbsG, target.FatG), target));
        return new Menu(MenuPlanner.Plan.Select(p => new MenuMeal(p.Meal, items.Where(i => i.Food.Meals[0] == p.Meal).ToList())).ToList());
    }

    /// <summary>The totals a meal can have, by its rules.</summary>
    private static List<Row> MealTable(MenuTarget target, List<MenuFood> foods, decimal share, FoodCategory[][] mustHave, double step)
    {
        var most = Shares.Of(new Totals(target.Kcal * share * MenuPlanner.MealTolerance, 0, 0, 0), target).Kcal;
        List<Row> table = [Row.Empty];
        foreach (var kind in foods.GroupBy(MenuPlanner.GroupOf))
        {
            var needed = mustHave.Any(group => group.Contains(kind.Key));
            table = Join(table, Choices(target, kind.ToList(), MenuPlanner.MostOfAKind(kind.Key), needed), most, step);
        }

        return table;
    }

    /// <summary>What a meal can have of one kind of food: nothing, some portions of one food, or of two.</summary>
    private static List<Row> Choices(MenuTarget target, List<MenuFood> kind, int mostFoods, bool needed)
    {
        var single = kind
            .Select(f => Enumerable.Range(1, f.MaxPortions)
                .Select(n => new MenuItem(f, n))
                .Select(item => new Row(Shares.Of(item.Totals, target), needed && item.Portions == 1, item))
                .ToList())
            .ToList();
        var choices = single.SelectMany(rows => rows).ToList();
        if (!needed)
        {
            choices.Add(Row.Empty);
        }

        if (mostFoods > 1)
        {
            choices.AddRange(from first in Enumerable.Range(0, single.Count)
                             from second in Enumerable.Range(first + 1, single.Count - first - 1)
                             from a in single[first]
                             from b in single[second]
                             select new Row(a.Total.Add(b.Total), false, null, a, b));
        }

        return choices;
    }

    /// <summary>
    /// Each row of the one table with each of the other: the step of the dynamic programming. Of the rows with about the
    /// same total only the first stays.
    /// </summary>
    /// <param name="mostKcal">Rows over it are left out, except the least a meal must have.</param>
    private static List<Row> Join(List<Row> left, List<Row> right, double mostKcal, double step)
    {
        var table = new Dictionary<(int, int, int, int, bool), Row>();
        foreach (var a in left)
        {
            foreach (var b in right)
            {
                var total = a.Total.Add(b.Total);
                var least = a.Least && b.Least;
                if (total.Kcal > mostKcal && !least)
                {
                    continue;
                }

                var key = (Cell(total.Kcal, step), Cell(total.Protein, step), Cell(total.Carbs, step), Cell(total.Fat, step), least);
                if (!table.ContainsKey(key))
                {
                    table.Add(key, new Row(total, least, null, a, b));
                }
            }
        }

        return [.. table.Values];
    }

    private static int Cell(double share, double step) => (int)Math.Round(share / step);

    /// <summary>
    /// What is in the row of the one table and the row of the other that are together closest to the target. Only the best
    /// pair is needed here, so no table is made of all of them.
    /// </summary>
    private static List<MenuItem> BestPair(List<Row> left, List<Row> right, Shares target)
    {
        // The totals of a table one after another in memory: there are many millions of pairs.
        var totals = right.Select(r => r.Total).ToArray();
        var (first, second, closest) = (0, 0, double.MaxValue);
        for (var i = 0; i < left.Count; i++)
        {
            var rest = target.Subtract(left[i].Total);
            for (var j = 0; j < totals.Length; j++)
            {
                var distance = rest.DistanceTo(in totals[j]);
                if (distance < closest)
                {
                    (first, second, closest) = (i, j, distance);
                }
            }
        }

        return [.. left[first].Items(), .. right[second].Items()];
    }

    /// <summary>
    /// A total as shares of the target, with the calories counted twice. The distance of <see cref="MenuPlanner.Distance"/>
    /// is then the sum of the four differences, and a step is worth the same in each of them.
    /// </summary>
    private readonly record struct Shares(double Kcal, double Protein, double Carbs, double Fat)
    {
        public static Shares Of(Totals totals, MenuTarget target)
        {
            static double Share(decimal value, decimal target) => target <= 0 ? 0 : (double)(value / target);
            return new Shares(2 * Share(totals.Kcal, target.Kcal), Share(totals.ProteinG, target.ProteinG), Share(totals.CarbsG, target.CarbsG), Share(totals.FatG, target.FatG));
        }

        public Shares Add(Shares other) => new(Kcal + other.Kcal, Protein + other.Protein, Carbs + other.Carbs, Fat + other.Fat);

        public Shares Subtract(Shares other) => new(Kcal - other.Kcal, Protein - other.Protein, Carbs - other.Carbs, Fat - other.Fat);

        public double DistanceTo(in Shares other) =>
            Math.Abs(Kcal - other.Kcal) + Math.Abs(Protein - other.Protein) + Math.Abs(Carbs - other.Carbs) + Math.Abs(Fat - other.Fat);
    }

    /// <summary>A total that can be reached, and how: by one food, or by two rows of smaller tables.</summary>
    /// <param name="Least">Only one portion of each thing the meal must have; that is allowed whatever its calories.</param>
    private sealed record Row(Shares Total, bool Least, MenuItem? Item = null, Row? Left = null, Row? Right = null)
    {
        public static readonly Row Empty = new(default, true);

        public IEnumerable<MenuItem> Items() =>
            Item is { } item ? [item] : (Left?.Items() ?? []).Concat(Right?.Items() ?? []);
    }
}
