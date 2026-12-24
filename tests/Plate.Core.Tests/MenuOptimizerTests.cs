using FluentAssertions;
using Plate.Core.Analysis;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using static Plate.Core.Tests.MenuPlannerTests;

namespace Plate.Core.Tests;

/// <summary>The sample menu by dynamic programming, next to the greedy one (SPEC 14.9).</summary>
public class MenuOptimizerTests
{
    private static readonly FoodCategory[] Main = [FoodCategory.Meat, FoodCategory.FishAndSeafood, FoodCategory.Legumes];

    private static decimal Off(Menu menu, MenuTarget target) => MenuPlanner.Distance(menu.Totals, target);

    [Fact]
    public void It_finds_the_portions_the_greedy_algorithm_misses()
    {
        // Only the calories count: 1000 for the day, so breakfast can have up to 25% · 1.1 = 275 kcal.
        // A portion of bread is 55 kcal and one of cheese 100. Breakfast must have both: 155 kcal.
        // Greedy: another bread makes 210 and another cheese 255, so the cheese is added. One more bread would be 310: the end.
        // Without the second cheese there is room for three breads: 100 + 3 · 55 = 265, which is closer.
        // The two differ by 2%, so the step has to be smaller than that.
        var target = new MenuTarget(1000, 0, 0, 0);
        var bread = Food("Bread", FoodCategory.BreadAndGrains, 220, 0, 0, 0, [Meal.Breakfast], 25, 4);
        var cheese = Food("Cheese", FoodCategory.DairyAndEggs, 200, 0, 0, 0, [Meal.Breakfast], 50, 2);

        var greedy = MenuPlanner.Create(target, [bread, cheese]);
        var best = MenuOptimizer.Create(target, [bread, cheese], 0.01);

        greedy.Meals[0].Items.Should().BeEquivalentTo([new MenuItem(bread, 1), new MenuItem(cheese, 2)]);
        best.Meals[0].Items.Should().BeEquivalentTo([new MenuItem(bread, 3), new MenuItem(cheese, 1)]);
        (Off(greedy, target), Off(best, target)).Should().Be((1.49m, 1.47m));
    }

    [Theory]
    [InlineData(700, 40)]
    [InlineData(1100, 70)]
    [InlineData(1500, 90)]
    [InlineData(1900, 150)]
    public void It_finds_the_best_of_all_possible_menus(int kcal, int protein)
    {
        var target = Target(kcal, protein);
        MenuFood[] foods =
        [
            Food("Eggs", FoodCategory.DairyAndEggs, 155, 12.6, 1.1, 10.6, [Meal.Breakfast], 50, 3),
            Food("Oats", FoodCategory.BreadAndGrains, 379, 13.2, 67.7, 6.5, [Meal.Breakfast], 40, 2),
            Food("Rye bread", FoodCategory.BreadAndGrains, 259, 8.5, 48.3, 3.3, [Meal.Breakfast], 35, 2),
            Food("Chicken breast", FoodCategory.Meat, 165, 31, 0, 3.6, [Meal.Lunch], 100, 2),
            Food("Lentils", FoodCategory.Legumes, 116, 9, 20.1, 0.4, [Meal.Lunch], 150, 2),
            Food("Rice", FoodCategory.BreadAndGrains, 130, 2.4, 28.6, 0.2, [Meal.Lunch], 100, 2),
            Food("Tomatoes", FoodCategory.Vegetables, 18, 0.9, 3.9, 0.2, [Meal.Lunch], 150, 1),
            Food("Apple", FoodCategory.Fruit, 52, 0.3, 13.8, 0.2, [Meal.Snack], 150, 1),
            Food("Walnuts", FoodCategory.NutsAndSeeds, 654, 15.2, 13.7, 65.2, [Meal.Snack], 15, 2),
            Food("Trout", FoodCategory.FishAndSeafood, 168, 23.8, 0, 7.4, [Meal.Dinner], 150, 1),
            Food("Pasta", FoodCategory.BreadAndGrains, 158, 5.8, 30.9, 0.9, [Meal.Dinner], 100, 3),
            Food("Cabbage", FoodCategory.Vegetables, 25, 1.3, 5.8, 0.1, [Meal.Dinner], 150, 2),
            Food("Olive oil", FoodCategory.FatsAndOils, 884, 0, 0, 100, [Meal.Dinner], 10, 2),
        ];
        var closest = AllMenus(target, foods).Min(day => MenuPlanner.Distance(day, target));

        // With a step this small nothing is rounded together, so it is the best menu; the usual step comes near it.
        Off(MenuOptimizer.Create(target, foods, 0.0000001), target).Should().BeApproximately(closest, 0.0000001m);
        Off(MenuOptimizer.Create(target, foods), target).Should().BeInRange(closest - 0.0000001m, closest + (decimal)MenuOptimizer.Step);
    }

    /// <summary>The totals of every menu the rules allow, by trying all of them. The rules are written again on purpose.</summary>
    private static List<Totals> AllMenus(MenuTarget target, MenuFood[] foods)
    {
        (Meal Meal, decimal Share)[] meals = [(Meal.Breakfast, 0.25m), (Meal.Lunch, 0.35m), (Meal.Snack, 0.10m), (Meal.Dinner, 0.30m)];
        List<Totals> days = [Totals.Zero];
        foreach (var (meal, share) in meals)
        {
            List<List<MenuItem>> variants = [[]];
            foreach (var food in foods.Where(f => f.Meals[0] == meal))
            {
                variants = variants.SelectMany(v => Enumerable.Range(0, food.MaxPortions + 1).Select(n => n == 0 ? v : [.. v, new MenuItem(food, n)])).ToList();
            }

            var allowed = variants
                .Where(v =>
                {
                    int Of(params FoodCategory[] categories) => v.Count(i => categories.Contains(i.Food.Category));
                    var hasAll = meal switch
                    {
                        Meal.Breakfast => Of(FoodCategory.BreadAndGrains) > 0 && Of(FoodCategory.DairyAndEggs) > 0,
                        Meal.Snack => Of(FoodCategory.Fruit) > 0,
                        _ => Of(Main) > 0 && Of(FoodCategory.BreadAndGrains) > 0 && Of(FoodCategory.Vegetables) > 0,
                    };
                    var needed = meal switch { Meal.Breakfast => 2, Meal.Snack => 1, _ => 3 };
                    var onlyTheLeast = v.Count == needed && v.All(i => i.Portions == 1);
                    return hasAll && Of(Main) <= 1 && Of(FoodCategory.FatsAndOils) <= 1
                           && (onlyTheLeast || v.Sum(i => i.Totals.Kcal) <= target.Kcal * share * 1.1m);
                })
                .Select(v => v.Aggregate(Totals.Zero, (sum, i) => sum.Add(i.Totals)))
                .ToList();
            days = days.SelectMany(day => allowed.Select(day.Add)).ToList();
        }

        return days;
    }

    [Theory]
    [InlineData(1500, 90)]
    [InlineData(2168, 180)]
    [InlineData(2810, 160)]
    [InlineData(3800, 180)]
    public void It_keeps_the_rules_and_comes_closer_than_the_greedy_menu_of_the_same_foods(int kcal, int protein)
    {
        var target = Target(kcal, protein);
        for (var number = 0; number < 5; number++)
        {
            var foods = MenuOptimizer.Deal(Kitchen, number);
            var menu = MenuOptimizer.Create(target, foods, 0.05);

            Off(menu, target).Should().BeLessThan(Off(MenuPlanner.Create(target, foods, number), target), "menu {0} for {1} kcal", number, kcal);
            menu.Meals.Select(m => m.Meal).Should().Equal(Meal.Breakfast, Meal.Lunch, Meal.Snack, Meal.Dinner);
            menu.Meals.SelectMany(m => m.Items).Select(i => i.Food.Id).Should().OnlyHaveUniqueItems("no food comes twice in a day");
            foreach (var (meal, share) in menu.Meals.Zip([0.25m, 0.35m, 0.10m, 0.30m]))
            {
                meal.Items.Should().OnlyContain(i => i.Food.Meals.Contains(meal.Meal) && i.Portions >= 1 && i.Portions <= i.Food.MaxPortions);
                meal.Items.Count(i => Main.Contains(i.Food.Category)).Should().Be(meal.Meal is Meal.Lunch or Meal.Dinner ? 1 : 0);
                meal.Items.Count(i => i.Food.Category == FoodCategory.FatsAndOils).Should().BeLessThanOrEqualTo(1);
                meal.Items.GroupBy(i => i.Food.Category).Should().OnlyContain(g => g.Count() <= MenuPlanner.FoodsOfAKindPerMeal);
                if (meal.Items.Any(i => i.Portions > 1))
                {
                    meal.Totals.Kcal.Should().BeLessThanOrEqualTo(kcal * share * MenuPlanner.MealTolerance + 0.001m);
                }
            }
        }
    }

    [Fact]
    public void What_a_meal_must_have_stays_in_it_even_over_its_calories()
    {
        // 25% · 1.1 of 400 kcal is 110 for breakfast, and one portion of each is already 160.
        var bread = Food("Bread", FoodCategory.BreadAndGrains, 200, 10, 38, 1, [Meal.Breakfast], 30, 3);
        var cheese = Food("Cheese", FoodCategory.DairyAndEggs, 200, 12, 2, 16, [Meal.Breakfast], 50, 3);
        MenuOptimizer.Create(new MenuTarget(400, 25, 45, 13), [bread, cheese]).Meals[0].Items
            .Should().BeEquivalentTo([new MenuItem(bread, 1), new MenuItem(cheese, 1)]);
    }

    [Fact]
    public void Every_food_is_dealt_to_one_meal_it_suits()
    {
        for (var number = 0; number < 20; number++)
        {
            var dealt = MenuOptimizer.Deal(Kitchen, number);

            dealt.Select(f => f.Id).Should().OnlyHaveUniqueItems();
            dealt.Should().OnlyContain(f => f.Meals.Count == 1 && Kitchen.Single(k => k.Id == f.Id).Meals.Contains(f.Meals[0]));
            dealt.GroupBy(f => (f.Category, f.Meals[0])).Should().OnlyContain(g => g.Count() <= MenuPlanner.FoodsPerCategory);
            dealt.Count(f => f.Category == FoodCategory.Meat).Should().Be(3, "there is room for all of the meat");
        }

        static string Text(int number) => string.Join("; ", MenuOptimizer.Deal(Kitchen, number).Select(f => $"{f.Name} {f.Meals[0]}"));
        Text(5).Should().Be(Text(5)).And.NotBe(Text(6));
    }

    [Fact]
    public void A_food_for_several_meals_has_to_be_dealt_first()
    {
        FluentActions.Invoking(() => MenuOptimizer.Create(Target(2200, 110), Kitchen)).Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Without_foods_the_meals_are_empty()
    {
        MenuOptimizer.Create(Target(2200, 110), []).Meals.Should().HaveCount(4).And.OnlyContain(m => m.Items.Count == 0);
    }
}
