using FluentAssertions;
using Plate.Core.Analysis;
using Plate.Core.Domain;
using Plate.Core.Nutrition;

namespace Plate.Core.Tests;

/// <summary>The sample menu (SPEC 14.9). The menus from the app's own foods are checked in MenuTests of the web project.</summary>
public class MenuPlannerTests
{
    private static readonly Meal[] MainMeals = [Meal.Lunch, Meal.Dinner];
    private static readonly Meal[] LightMeals = [Meal.Breakfast, Meal.Snack];
    private static int nextId;

    internal static MenuFood Food(string name, FoodCategory category, double kcal, double protein, double carbs, double fat, Meal[] meals, int portion, int max = 2) =>
        new(++nextId, name, category, new Per100g((decimal)kcal, (decimal)protein, (decimal)carbs, (decimal)fat), meals, portion, max);

    /// <summary>Several foods of each category, with the values from USDA that the app has.</summary>
    internal static readonly MenuFood[] Kitchen =
    [
        Food("Eggs", FoodCategory.DairyAndEggs, 155, 12.6, 1.1, 10.6, [Meal.Breakfast], 50, 3),
        Food("Yogurt", FoodCategory.DairyAndEggs, 77.3, 3.8, 5.6, 4.5, LightMeals, 200),
        Food("Greek yogurt", FoodCategory.DairyAndEggs, 94.5, 8.8, 4.8, 4.4, LightMeals, 150),
        Food("Cottage cheese", FoodCategory.DairyAndEggs, 98, 11.1, 3.4, 4.3, LightMeals, 100),
        Food("Oats", FoodCategory.BreadAndGrains, 379, 13.2, 67.7, 6.5, [Meal.Breakfast], 40, 4),
        Food("Wholemeal bread", FoodCategory.BreadAndGrains, 254, 12.3, 43.1, 3.6, [Meal.Breakfast, .. MainMeals], 35, 4),
        Food("Rye bread", FoodCategory.BreadAndGrains, 259, 8.5, 48.3, 3.3, [Meal.Breakfast, .. MainMeals], 35, 4),
        Food("Rice", FoodCategory.BreadAndGrains, 130, 2.4, 28.6, 0.2, MainMeals, 100, 4),
        Food("Pasta", FoodCategory.BreadAndGrains, 158, 5.8, 30.9, 0.9, MainMeals, 100, 4),
        Food("Chicken breast", FoodCategory.Meat, 165, 31, 0, 3.6, MainMeals, 100, 3),
        Food("Pork tenderloin", FoodCategory.Meat, 143, 26.2, 0, 3.5, MainMeals, 100, 3),
        Food("Beef", FoodCategory.Meat, 191, 32.4, 0, 6.8, MainMeals, 100, 3),
        Food("Salmon", FoodCategory.FishAndSeafood, 206, 22.1, 0, 12.4, MainMeals, 120, 1),
        Food("Trout", FoodCategory.FishAndSeafood, 168, 23.8, 0, 7.4, MainMeals, 150, 1),
        Food("Lentils", FoodCategory.Legumes, 116, 9, 20.1, 0.4, MainMeals, 150, 3),
        Food("Beans", FoodCategory.Legumes, 139, 9.7, 25.1, 0.4, MainMeals, 150, 3),
        Food("Tofu", FoodCategory.Legumes, 144, 17.3, 2.8, 8.7, MainMeals, 120, 3),
        Food("Potatoes", FoodCategory.Vegetables, 86, 1.7, 20, 0.1, MainMeals, 150),
        Food("Tomatoes", FoodCategory.Vegetables, 18, 0.9, 3.9, 0.2, [Meal.Breakfast, .. MainMeals], 150),
        Food("Cucumber", FoodCategory.Vegetables, 13.9, 0.6, 3, 0.2, [Meal.Breakfast, .. MainMeals], 150),
        Food("Cabbage", FoodCategory.Vegetables, 25, 1.3, 5.8, 0.1, MainMeals, 150),
        Food("Peppers", FoodCategory.Vegetables, 26, 1, 6, 0.3, [Meal.Breakfast, .. MainMeals], 100),
        Food("Carrots", FoodCategory.Vegetables, 41, 0.9, 9.6, 0.2, MainMeals, 100),
        Food("Broccoli", FoodCategory.Vegetables, 35, 2.4, 7.2, 0.4, MainMeals, 150),
        Food("Zucchini", FoodCategory.Vegetables, 15, 1.1, 2.7, 0.4, MainMeals, 150),
        Food("Apple", FoodCategory.Fruit, 52, 0.3, 13.8, 0.2, LightMeals, 150),
        Food("Banana", FoodCategory.Fruit, 89, 1.1, 22.8, 0.3, LightMeals, 120),
        Food("Orange", FoodCategory.Fruit, 47, 0.9, 11.8, 0.1, LightMeals, 150),
        Food("Walnuts", FoodCategory.NutsAndSeeds, 654, 15.2, 13.7, 65.2, LightMeals, 15),
        Food("Almonds", FoodCategory.NutsAndSeeds, 579, 21.2, 21.6, 49.9, LightMeals, 15),
        Food("Olive oil", FoodCategory.FatsAndOils, 884, 0, 0, 100, MainMeals, 10),
        Food("Butter", FoodCategory.FatsAndOils, 717, 0.9, 0.1, 81.1, [Meal.Breakfast], 10, 1),
    ];

    private static readonly FoodCategory[] Main = [FoodCategory.Meat, FoodCategory.FishAndSeafood, FoodCategory.Legumes];

    /// <summary>A target as the app sets it: protein by weight, 30% of the calories from fat, the rest from carbs.</summary>
    internal static MenuTarget Target(int kcal, int protein)
    {
        var fat = kcal * 0.30m / 9m;
        return new MenuTarget(kcal, protein, (kcal - 4 * protein - 9 * fat) / 4m, fat);
    }

    [Fact]
    public void The_distance_counts_the_calories_twice()
    {
        // 10% too many kcal, half the protein, the carbs exact, a quarter of the fat missing: 0.2 + 0.5 + 0 + 0.25.
        MenuPlanner.Distance(new Totals(2200, 60, 250, 45), new MenuTarget(2000, 120, 250, 60)).Should().Be(0.95m);
        MenuPlanner.Distance(Totals.Zero, new MenuTarget(2000, 120, 250, 60)).Should().Be(5);
        MenuPlanner.Distance(new Totals(100, 0, 0, 0), new MenuTarget(100, 0, 0, 0)).Should().Be(0, "a part of the target that is zero isn't compared");
    }

    [Fact]
    public void Each_step_adds_the_portion_that_brings_the_day_closest_to_the_target()
    {
        // The day: 1000 kcal, 50 g protein, 110 g carbs, 40 g fat, so breakfast can have up to 25% · 1.1 = 275 kcal.
        // A portion of bread is 60 kcal, 3 protein, 11 carbs, 0.4 fat; one of cheese is 100 kcal, 6, 1, 8.
        // Breakfast must have both: 160 kcal, 9, 12, 8.4. Distance 2·0.84 + 0.82 + 0.8909 + 0.79 = 4.1809.
        // Another bread:  220, 12, 23, 8.8  → 2·0.78 + 0.76 + 0.7909 + 0.78 = 3.8909
        // Another cheese: 260, 15, 13, 16.4 → 2·0.74 + 0.70 + 0.8818 + 0.59 = 3.6518, so the cheese is added.
        // After that a bread would make 320 kcal, over what breakfast can have, and the menu is ready.
        var bread = Food("Bread", FoodCategory.BreadAndGrains, 200, 10, 36.6667, 1.3333, [Meal.Breakfast], 30, 3);
        var cheese = Food("Cheese", FoodCategory.DairyAndEggs, 200, 12, 2, 16, [Meal.Breakfast], 50, 3);

        var breakfast = MenuPlanner.Create(new MenuTarget(1000, 50, 110, 40), [bread, cheese]).Meals[0];

        breakfast.Items.Should().Equal(new MenuItem(bread, 1), new MenuItem(cheese, 2));
        breakfast.Totals.Kcal.Should().Be(260);
    }

    [Fact]
    public void It_stops_when_no_portion_brings_the_day_closer()
    {
        // 100 kcal of bread for a target of 120 is 17% under; two portions are 67% over.
        var bread = Food("Bread", FoodCategory.BreadAndGrains, 200, 10, 38, 1, [Meal.Breakfast], 50, 3);
        MenuPlanner.Create(new MenuTarget(120, 6, 23, 0.6m), [bread]).Meals[0].Items.Should().Equal(new MenuItem(bread, 1));
    }

    [Theory]
    [InlineData(1500, 90)]
    [InlineData(1800, 130)]
    [InlineData(2168, 180)]
    [InlineData(2200, 120)]
    [InlineData(2810, 160)]
    [InlineData(3300, 170)]
    [InlineData(3800, 180)]
    public void Every_menu_is_close_to_its_target_and_each_meal_is_a_meal(int kcal, int protein)
    {
        var target = Target(kcal, protein);
        for (var number = 0; number < 50; number++)
        {
            var menu = MenuPlanner.Create(target, Kitchen, number);

            menu.Totals.Kcal.Should().BeInRange(kcal * 0.9m, kcal * 1.1m, "menu {0} for {1} kcal", number, kcal);
            menu.Totals.ProteinG.Should().BeGreaterThan(protein * 0.9m, "menu {0} for {1} kcal", number, kcal);
            menu.Meals.Select(m => m.Meal).Should().Equal(Meal.Breakfast, Meal.Lunch, Meal.Snack, Meal.Dinner);
            menu.Meals.SelectMany(m => m.Items).Select(i => i.Food.Id).Should().OnlyHaveUniqueItems("no food comes twice in a day");
            foreach (var meal in menu.Meals)
            {
                meal.Items.Should().OnlyContain(i => i.Food.Meals.Contains(meal.Meal) && i.Portions >= 1 && i.Portions <= i.Food.MaxPortions);
                meal.Items.Count(i => Main.Contains(i.Food.Category)).Should().BeLessThanOrEqualTo(1, "a meal has one main dish");
                meal.Items.GroupBy(i => i.Food.Category).Should().OnlyContain(g => g.Count() <= MenuPlanner.FoodsOfAKindPerMeal);
            }
            foreach (var meal in menu.Meals.Where(m => MainMeals.Contains(m.Meal)))
            {
                meal.Items.Should().Contain(i => Main.Contains(i.Food.Category)).And.Contain(i => i.Food.Category == FoodCategory.Vegetables);
            }
        }
    }

    [Fact]
    public void The_same_number_gives_the_same_menu_and_another_one_other_foods()
    {
        var target = Target(2500, 150);
        static string Text(Menu menu) => string.Join("; ", menu.Meals.SelectMany(m => m.Items).Select(i => $"{i.Food.Name} {i.Grams}"));

        Text(MenuPlanner.Create(target, Kitchen, 5)).Should().Be(Text(MenuPlanner.Create(target, Kitchen, 5)));
        Enumerable.Range(0, 20).Select(n => Text(MenuPlanner.Create(target, Kitchen, n))).Distinct().Count().Should().BeGreaterThan(15);
    }

    [Fact]
    public void Categories_can_be_left_out()
    {
        FoodCategory[] without = [FoodCategory.Meat, FoodCategory.FishAndSeafood, FoodCategory.NutsAndSeeds];
        for (var number = 0; number < 50; number++)
        {
            var menu = MenuPlanner.Create(Target(2200, 110), Kitchen, number, without);
            menu.Meals.SelectMany(m => m.Items).Should().NotContain(i => without.Contains(i.Food.Category));
        }
    }

    [Fact]
    public void Without_foods_the_meals_are_empty()
    {
        MenuPlanner.Create(Target(2200, 110), []).Meals.Should().HaveCount(4).And.OnlyContain(m => m.Items.Count == 0);
    }
}
