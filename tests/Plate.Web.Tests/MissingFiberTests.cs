using System.Globalization;
using FluentAssertions;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Web.Data;
using Plate.Web.Data.Seed;
using Plate.Web.Features.Food;
using Plate.Web.Integrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Plate.Web.Tests;

/// <summary>Fiber and saturated fat that databases seeded earlier lack are filled at startup, down to saved recipes (SPEC 5.12, 6.3).</summary>
public class MissingFiberTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string Beef = "Beef, ground, 80% lean meat / 20% fat, raw";
    private const string Sirene = "Бяло саламурено сирене краве";
    private static readonly DateOnly Day = new(2026, 12, 1);

    private static IQueryable<FoodItem> Usda(AppDbContext db, string name) =>
        db.FoodItems.IgnoreQueryFilters().AsNoTracking().Where(f => f.Source == FoodSource.Usda && f.OwnerUserId == null && f.Name == name);

    /// <summary>A database of its own with every seed, and the given foods' fiber and saturated fat forgotten, as an older CSV left them.</summary>
    private async Task<string> OlderDatabaseAsync(params string[] forgotten)
    {
        var connection = await fixture.NewDatabaseAsync($"fiber_{Guid.NewGuid():N}");
        await StartAsync(connection);
        await using var db = fixture.CreateContext(null, connection);
        await db.FoodItems.IgnoreQueryFilters().Where(f => f.Source == FoodSource.Usda && forgotten.Contains(f.Name))
            .ExecuteUpdateAsync(u => u.SetProperty(f => f.FiberPer100g, (decimal?)null).SetProperty(f => f.SaturatedFatPer100g, (decimal?)null));
        return connection;
    }

    /// <summary>What the app does at startup; returns its fixups log line.</summary>
    private async Task<string> StartAsync(string connection)
    {
        var logs = new LogCapture();
        await using var db = fixture.CreateContext(null, connection);
        await StartupData.PrepareAsync(db, new ConfigurationBuilder().Build(), AppContext.BaseDirectory, logs.CreateLogger("app"), default);
        return logs.Starting("Startup fixups: ").Single().Text;
    }

    [Theory]
    [InlineData(Beef, 0.0)]
    [InlineData("Chicken, breast, boneless, skinless, raw", 0.0)]
    [InlineData("Cheese, cheddar", 0.0)]
    [InlineData("Raspberries, raw", 6.5)]
    [InlineData("Blueberries, raw", 2.4)]
    [InlineData("Celery, raw", 1.6)]
    [InlineData("Oats, whole grain, rolled, old fashioned", 10.42)]
    [InlineData("Bananas, ripe and slightly ripe, raw", 1.7)]
    [InlineData("Mollusks, clam, mixed species, cooked, breaded and fried", null)]
    [InlineData("Sausage, pork, chorizo, link or ground, cooked, pan-fried", null)]
    [InlineData("Cheese, feta, whole milk, crumbled", null)]
    [InlineData("Lettuce, iceberg, raw", null)]
    [InlineData("Potatoes, russet, without skin, raw", null)]
    [InlineData("Apple juice, with added vitamin C, from concentrate, shelf stable", null)]
    public async Task The_shipped_USDA_foods_say_zero_only_where_there_is_no_fiber(string name, double? fiber)
    {
        await using var db = fixture.CreateContext(null);

        (await Usda(db, name).Select(f => f.FiberPer100g).SingleAsync()).Should().Be((decimal?)fiber);
    }

    [Fact]
    public async Task A_database_seeded_before_gets_the_missing_USDA_values_and_keeps_those_it_has()
    {
        const string garlic = "Garlic, raw", blueberries = "Blueberries, raw", lettuce = "Lettuce, iceberg, raw";
        var connection = await OlderDatabaseAsync(Beef, "Raspberries, raw", blueberries);
        var userId = Guid.NewGuid().ToString();
        await using (var db = fixture.CreateContext(null, connection))
        {
            // Half known: only the unknown half is filled. And a value corrected by hand differs from the CSV's.
            await db.FoodItems.IgnoreQueryFilters().Where(f => f.Name == garlic).ExecuteUpdateAsync(u => u.SetProperty(f => f.SaturatedFatPer100g, (decimal?)null));
            await db.FoodItems.IgnoreQueryFilters().Where(f => f.Name == blueberries).ExecuteUpdateAsync(u => u.SetProperty(f => f.FiberPer100g, 3.3m));
            db.Users.Add(new AppUser { Id = userId, UserName = userId });
            db.FoodItems.Add(new FoodItem { Name = Beef, OwnerUserId = userId, AddedByUserId = userId, Source = FoodSource.Manual, KcalPer100g = 250, ProteinPer100g = 17, FatPer100g = 20 });
            await db.SaveChangesAsync();
        }

        await StartAsync(connection);

        await using var check = fixture.CreateContext(null, connection);
        (await Usda(check, Beef).SingleAsync()).Should().Match<FoodItem>(f => f.FiberPer100g == 0 && f.SaturatedFatPer100g == 6.84m && f.KcalPer100g == 247.8m);
        (await Usda(check, "Raspberries, raw").SingleAsync()).Should().Match<FoodItem>(f => f.FiberPer100g == 6.5m && f.SaturatedFatPer100g == 0.01m);
        (await Usda(check, garlic).SingleAsync()).Should().Match<FoodItem>(f => f.FiberPer100g == 2.7m && f.SaturatedFatPer100g == 0.07m);
        (await Usda(check, blueberries).SingleAsync()).Should().Match<FoodItem>(f => f.FiberPer100g == 3.3m && f.SaturatedFatPer100g == 0.03m);
        (await Usda(check, lettuce).SingleAsync()).FiberPer100g.Should().BeNull();
        (await check.FoodItems.IgnoreQueryFilters().SingleAsync(f => f.OwnerUserId == userId)).Should().Match<FoodItem>(f => f.FiberPer100g == null && f.SaturatedFatPer100g == null);
    }

    private static FoodItem Reference(string nameBg, decimal kcal, decimal carbs = 0, decimal? fiber = null) =>
        new() { Name = nameBg, NameBg = nameBg, Source = FoodSource.Reference, KcalPer100g = kcal, CarbsPer100g = carbs, FiberPer100g = fiber };

    [Fact]
    public async Task Listed_reference_foods_get_their_fiber_and_the_rest_stay_unknown()
    {
        var userId = await fixture.CreateUserAsync();
        var own = Reference("Извара", 154);
        (own.OwnerUserId, own.Source) = (userId, FoodSource.Manual);
        await using (var db = fixture.CreateContext(null))
        {
            db.FoodItems.AddRange(Reference(Sirene, 299, 3), Reference("Телешка кайма", 332), Reference("Скариди", 106, 1), Reference("Кашкавал краве", 358, 2, fiber: 0.4m),
                Reference("Кайма смес", 301, 1.4m), Reference("Хуск", 0), Reference("Инулин", 0), Reference("Мусака", 130, 17.5m), Reference("Кренвирши", 225, 1.2m), Reference("Маруля айсберг", 14, 3), own);
            await db.SaveChangesAsync();
        }

        await using (var db = fixture.CreateContext(null))
        {
            (await DataFixups.RunAsync(db, default)).ReferenceFiber.Should().Be(7);
            (await DataFixups.RunAsync(db, default)).Total.Should().Be(0, "a second start finds nothing to change");
        }

        await using var check = fixture.CreateContext(null);
        var fiber = await check.FoodItems.IgnoreQueryFilters().Where(f => f.Source == FoodSource.Reference && f.OwnerUserId == null && f.Barcode == null && f.Brand == null)
            .ToDictionaryAsync(f => f.NameBg!, f => f.FiberPer100g);
        fiber.Should().Contain(new Dictionary<string, decimal?>
        {
            [Sirene] = 0, ["Телешка кайма"] = 0, ["Скариди"] = 0, ["Кашкавал краве"] = 0.4m, ["Кайма смес"] = 0,
            ["Хуск"] = 78, ["Инулин"] = 89, ["Мусака"] = 1.5m, ["Кренвирши"] = null, ["Маруля айсберг"] = null,
        });
        (await check.FoodItems.IgnoreQueryFilters().SingleAsync(f => f.OwnerUserId == userId)).FiberPer100g.Should().BeNull("a user's own food is theirs to fill in");
    }

    [Fact]
    public void The_reference_fiber_list_says_where_each_value_is_from_and_repeats_none()
    {
        static List<List<string>> Rows(string path) => File.ReadLines(path).Skip(1).Select(UsdaSeed.ParseCsvLine).ToList();
        var rows = Rows(DataFixups.ReferenceFiberPath);
        var usda = Rows(UsdaSeed.DefaultPath).GroupBy(f => f[1]).ToDictionary(g => g.Key, g => g.First()[7]);
        var animal = new[] { "meat", "fish", "shellfish", "dairy" };

        rows.Should().OnlyContain(f => f.Count == 4 && f[0].Length > 0 && f[1].Length > 0);
        rows.Select(f => f[0]).Should().OnlyHaveUniqueItems();
        rows.Select(f => f[2]).Distinct().Should().BeEquivalentTo([.. animal, "usda", "survey", "recipe", "supplement"]);
        rows.Where(f => animal.Contains(f[2])).Should().OnlyContain(f => f[3] == "0");
        rows.Where(f => f[2] == "supplement").Select(f => f[0]).Should().BeEquivalentTo("Хуск", "Инулин");
        foreach (var f in rows.Where(f => f[2] == "usda"))
        {
            usda.Should().ContainKey(f[1]);
            usda[f[1]].Should().NotBeEmpty($"{f[1]} gives {f[0]} its fiber");
            (decimal.Parse(usda[f[1]], CultureInfo.InvariantCulture) == 0).Should().Be(f[3] == "0", f[0]);
        }
    }

    [Fact]
    public async Task A_correction_that_keeps_the_energy_does_not_forget_known_fiber()
    {
        await using (var db = fixture.CreateContext(null))
        {
            var mustard = Reference("Ретро Горчица - Deroni", 148, 11.7m, fiber: 3.1m);
            mustard.SaturatedFatPer100g = 0.4m;
            db.FoodItems.Add(mustard);
            await db.SaveChangesAsync();
            await DataFixups.RunAsync(db, default);
        }

        await using var check = fixture.CreateContext(null);
        (await check.FoodItems.IgnoreQueryFilters().SingleAsync(f => f.NameBg == "Ретро Горчица - Deroni"))
            .Should().Match<FoodItem>(f => f.FiberPer100g == 3.1m && f.SaturatedFatPer100g == 0.4m);
    }

    private sealed record Saved(int RecipeId, Per100g Recipe, FoodLogEntry Entry, SavedMealItem Meal);

    /// <summary>A recipe with an ingredient of unknown fiber, logged once and kept in a saved meal.</summary>
    private async Task<Saved> LoggedRecipeAsync(UserScope s, string name, params (int FoodId, decimal Grams)[] foods)
    {
        var recipes = new RecipeService(s.Db, new FixedCurrentUser(s.UserId), TimeProvider.System, new FakeFoodParser(), s.Matcher, s.Foods);
        var recipe = await recipes.SaveAsync(null, name, 800, foods.Select((f, n) => new RecipeIngredientInput($"Part {n}", f.Grams, f.FoodId, new Per100g(1, 1, 1, 1))).ToList(), default);
        await s.FoodLog.AddAsync([new(Day, Meal.Dinner, name, 350, recipe.Per100(), recipe.Id, EntrySource.Search)], default);
        await s.SavedMeals.SaveFromMealAsync(Day, Meal.Dinner, name, default);
        return new Saved(recipe.Id, recipe.Per100(), await s.Db.FoodLog.AsNoTracking().SingleAsync(e => e.FoodItemId == recipe.Id), await s.Db.SavedMealItems.AsNoTracking().SingleAsync(i => i.FoodItemId == recipe.Id));
    }

    [Fact]
    public async Task A_saved_recipe_gains_its_fiber_and_nothing_logged_changes()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        await s.Db.FoodItems.Where(f => f.Name == Beef).ExecuteUpdateAsync(u => u.SetProperty(f => f.FiberPer100g, (decimal?)null));
        var changed = new FoodItem { Name = "Changed since", Source = FoodSource.OpenFoodFacts, KcalPer100g = 200, ProteinPer100g = 10, CarbsPer100g = 20, FatPer100g = 9 };
        s.Db.FoodItems.Add(changed);
        await s.Db.SaveChangesAsync();
        var beef = await Usda(s.Db, Beef).SingleAsync();
        var bulgur = await Usda(s.Db, "Bulgur, dry").SingleAsync();

        var lasagna = await LoggedRecipeAsync(s, "Lasagna", (beef.Id, 500), (bulgur.Id, 200));
        var other = await LoggedRecipeAsync(s, "Other", (changed.Id, 500), (bulgur.Id, 200));
        (lasagna.Recipe.Fiber, other.Recipe.Fiber).Should().Be(((decimal?)null, (decimal?)null), "too much of the energy has no fiber value");
        lasagna.Recipe.SaturatedFat.Should().NotBeNull();
        // Its product was read again with other values: the new fiber isn't the one of what went into the pot.
        await s.Db.FoodItems.Where(f => f.Id == changed.Id).ExecuteUpdateAsync(u => u.SetProperty(f => f.KcalPer100g, 150m).SetProperty(f => f.FiberPer100g, 8m));

        await using (var db = fixture.CreateContext(null))
        {
            await UsdaSeed.SeedAsync(db, UsdaSeed.DefaultPath, default);
            (await DataFixups.RunAsync(db, default)).RecipeValues.Should().Be(2, "the ingredient and the recipe's food");
            (await DataFixups.RunAsync(db, default)).RecipeValues.Should().Be(0);
        }

        await using var check = fixture.CreateContext(s.UserId);
        var recipe = await check.FoodItems.SingleAsync(f => f.Id == lasagna.RecipeId);
        recipe.Per100().Should().Be(lasagna.Recipe with { Fiber = 3.1m }, "200 g of bulgur at 12.5 g over the cooked 800 g; everything else as saved");
        (await check.RecipeIngredients.SingleAsync(i => i.FoodItemId == beef.Id)).FiberPer100g.Should().Be(0);
        (await check.FoodItems.SingleAsync(f => f.Id == other.RecipeId)).Per100().Should().Be(other.Recipe);
        (await check.FoodLog.AsNoTracking().SingleAsync(e => e.Id == lasagna.Entry.Id)).Should().BeEquivalentTo(lasagna.Entry);
        lasagna.Entry.FiberG.Should().BeNull();
        (await check.SavedMealItems.AsNoTracking().SingleAsync(i => i.Id == lasagna.Meal.Id)).Should().BeEquivalentTo(lasagna.Meal);
    }

    /// <summary>A migrated database of its own without the seeds, for what one start does to a few rows.</summary>
    private async Task<string> EmptyDatabaseAsync()
    {
        var connection = await fixture.NewDatabaseAsync($"fiber_{Guid.NewGuid():N}");
        await using var db = fixture.CreateContext(null, connection);
        await db.Database.MigrateAsync();
        return connection;
    }

    private static (FoodItem Food, RecipeIngredient Row) Part(FoodItem food, decimal grams, decimal? fiber = null, decimal? saturated = null) => (food, new()
    {
        Description = food.Name, Grams = grams, FiberPer100g = fiber, SaturatedFatPer100g = saturated,
        KcalPer100g = food.KcalPer100g, ProteinPer100g = food.ProteinPer100g, CarbsPer100g = food.CarbsPer100g, FatPer100g = food.FatPer100g,
    });

    /// <summary>Stores a recipe as saved before: its own values as given, whatever its ingredients say now.</summary>
    private async Task<int> StoreRecipeAsync(string connection, decimal? fiber, decimal? saturated, params (FoodItem Food, RecipeIngredient Row)[] parts)
    {
        await using var db = fixture.CreateContext(null, connection);
        var user = new AppUser { Id = Guid.NewGuid().ToString(), UserName = Guid.NewGuid().ToString("N") };
        var food = new FoodItem { Name = "Dish", OwnerUserId = user.Id, Source = FoodSource.Recipe, KcalPer100g = 111, ProteinPer100g = 11, CarbsPer100g = 1, FatPer100g = 1, FiberPer100g = fiber, SaturatedFatPer100g = saturated };
        db.Users.Add(user);
        db.FoodItems.AddRange(parts.Select(p => p.Food));
        await db.SaveChangesAsync();
        foreach (var part in parts)
        {
            part.Row.FoodItemId = part.Food.Id;
        }

        db.Recipes.Add(new Recipe { FoodItem = food, UpdatedAt = DateTimeOffset.UtcNow, Ingredients = [.. parts.Select(p => p.Row)] });
        await db.SaveChangesAsync();
        return food.Id;
    }

    private async Task<(FoodItem Food, List<RecipeIngredient> Parts, FixupCounts Counts)> FixAsync(string connection, int recipeId)
    {
        await using var db = fixture.CreateContext(null, connection);
        var counts = await DataFixups.RunAsync(db, default);
        await using var check = fixture.CreateContext(null, connection);
        return (await check.FoodItems.IgnoreQueryFilters().SingleAsync(f => f.Id == recipeId),
            await check.RecipeIngredients.IgnoreQueryFilters().Where(i => i.RecipeFoodItemId == recipeId).OrderBy(i => i.Id).ToListAsync(), counts);
    }

    private static FoodItem Shared(string name, decimal kcal, decimal? fiber, decimal? saturated) =>
        new() { Name = name, Source = FoodSource.OpenFoodFacts, KcalPer100g = kcal, ProteinPer100g = 5, CarbsPer100g = 10, FatPer100g = 8, FiberPer100g = fiber, SaturatedFatPer100g = saturated };

    [Fact]
    public async Task A_recipes_fiber_is_added_up_again_when_an_ingredient_gains_it_and_nothing_else_is()
    {
        var connection = await EmptyDatabaseAsync();
        // Known before, without the berries: they are under 5% of the energy. The saturated fat 9 can't be worked out from these.
        var id = await StoreRecipeAsync(connection, 1, 9, Part(Shared("Oats", 400, 9, 2), 300, fiber: 4, saturated: 1), Part(Shared("Berries", 20, 6, 3), 100, saturated: 0.5m));

        var (dish, parts, counts) = await FixAsync(connection, id);

        parts.Select(p => (p.FiberPer100g, p.SaturatedFatPer100g)).Should().Equal([(4, 1), (6, 0.5m)], "an ingredient's known values are the ones it was saved with");
        dish.Per100().Should().Be(new Per100g(111, 11, 1, 1, 4.5m, 9), "300 g at 4 g and 100 g at 6 g over 400 g; the rest as saved");
        counts.RecipeValues.Should().Be(2);
        (await FixAsync(connection, id)).Counts.Total.Should().Be(0);
    }

    [Fact]
    public async Task A_recipes_saturated_fat_is_added_up_again_without_its_fiber()
    {
        var connection = await EmptyDatabaseAsync();
        var id = await StoreRecipeAsync(connection, 7, null, Part(Shared("Cheese", 300, 2, 6), 200, fiber: 1));

        var (dish, parts, _) = await FixAsync(connection, id);

        parts.Single().Should().Match<RecipeIngredient>(p => p.FiberPer100g == 1 && p.SaturatedFatPer100g == 6);
        (dish.FiberPer100g, dish.SaturatedFatPer100g).Should().Be((7, 6));
    }

    [Theory]
    [InlineData("kcal")]
    [InlineData("protein")]
    [InlineData("carbs")]
    [InlineData("fat")]
    public async Task An_ingredient_takes_nothing_from_a_food_that_changed_since(string changed)
    {
        var connection = await EmptyDatabaseAsync();
        var part = Part(Shared("Oats", 400, 9, 2), 300);
        _ = changed switch
        {
            "kcal" => part.Row.KcalPer100g += 1,
            "protein" => part.Row.ProteinPer100g += 1,
            "carbs" => part.Row.CarbsPer100g += 1,
            _ => part.Row.FatPer100g += 1,
        };
        var id = await StoreRecipeAsync(connection, null, null, part);

        var (dish, parts, counts) = await FixAsync(connection, id);

        counts.Total.Should().Be(0);
        parts.Single().Should().Match<RecipeIngredient>(p => p.FiberPer100g == null && p.SaturatedFatPer100g == null);
        (dish.FiberPer100g, dish.SaturatedFatPer100g).Should().Be((null, null));
    }

    [Fact]
    public async Task A_recipe_counts_the_fiber_of_an_ingredient_without_energy_on_the_same_start()
    {
        var connection = await EmptyDatabaseAsync();
        var id = await StoreRecipeAsync(connection, null, null, Part(Reference("Телешка кайма", 332), 500), Part(Reference("Хуск", 0), 50));

        var (dish, parts, _) = await FixAsync(connection, id);

        parts.Select(p => p.FiberPer100g).Should().Equal(0, 78);
        dish.FiberPer100g.Should().Be(7.1m, "39 g of fiber in 550 g; without the husk's it would claim none");
    }

    /// <summary>Does something in the database just before the first save, like a person using the app meanwhile.</summary>
    private sealed class BeforeSave(Func<Task> action) : SaveChangesInterceptor
    {
        private Func<Task>? pending = action;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData e, InterceptionResult<int> result, CancellationToken ct = default)
        {
            var (now, later) = (e.Context!.ChangeTracker.Entries<RecipeIngredient>().Any() ? pending : null, pending);
            pending = now is null ? later : null;
            if (now is not null)
            {
                await now();
            }

            return result;
        }
    }

    [Fact]
    public async Task A_recipe_saved_during_the_start_is_left_for_the_next_one()
    {
        var connection = await EmptyDatabaseAsync();
        var id = await StoreRecipeAsync(connection, null, null, Part(Shared("Oats", 400, 9, 2), 300), Part(Shared("Milk", 60, 0, 1), 100));
        var saved = false;
        await using (var db = fixture.CreateContext(null, connection, new BeforeSave(async () =>
        {
            await using var other = fixture.CreateContext(null, connection);
            saved = await other.RecipeIngredients.IgnoreQueryFilters().Where(i => i.Grams == 100).ExecuteDeleteAsync() == 1;
        })))
        {
            (await DataFixups.RunAsync(db, default)).RecipeValues.Should().Be(0);
        }

        saved.Should().BeTrue();
        var (dish, parts, _) = await FixAsync(connection, id);
        parts.Single().FiberPer100g.Should().Be(9);
        (dish.FiberPer100g, dish.SaturatedFatPer100g).Should().Be((9, 2));
    }

    [Fact]
    public async Task Fiber_is_filled_only_in_shared_foods_of_the_listed_source()
    {
        var connection = await EmptyDatabaseAsync();
        await using (var db = fixture.CreateContext(null, connection))
        {
            var user = new AppUser { Id = Guid.NewGuid().ToString(), UserName = "cook" };
            FoodItem Own(FoodItem food)
            {
                (food.OwnerUserId, food.AddedByUserId) = (user.Id, user.Id);
                return food;
            }

            var product = Reference("Извара", 154);
            product.Source = FoodSource.OpenFoodFacts;
            db.Users.Add(user);
            db.FoodItems.AddRange(product, Own(Reference("Извара", 155)), Own(new FoodItem { Name = Beef, Source = FoodSource.Usda, KcalPer100g = 248 }),
                new FoodItem { Name = Beef, Source = FoodSource.Usda, KcalPer100g = 247.8m, SaturatedFatPer100g = 5 });
            await db.SaveChangesAsync();
            await UsdaSeed.SeedAsync(db, UsdaSeed.DefaultPath, default);
            await DataFixups.RunAsync(db, default);
        }

        await using var check = fixture.CreateContext(null, connection);
        (await check.FoodItems.IgnoreQueryFilters().OrderBy(f => f.KcalPer100g).Select(f => new { f.KcalPer100g, f.FiberPer100g, f.SaturatedFatPer100g }).ToListAsync())
            .Select(f => (f.KcalPer100g, f.FiberPer100g, f.SaturatedFatPer100g)).Should().Equal(
                [(154, null, null), (155, null, null), (247.8m, 0, 5), (248, null, null)], "only the shared USDA beef gains fiber, and it keeps its saturated fat");
    }

    [Fact]
    public async Task A_correction_that_changes_the_energy_drops_the_old_foods_fiber()
    {
        var connection = await EmptyDatabaseAsync();
        var fixes = Path.GetTempFileName();
        await File.WriteAllLinesAsync(fixes, ["name_bg,old_kcal,name_en,kcal,protein,carbs,fat,fiber,satfat", "Пробен грах,80,\"Peas, raw\",81,5.4,14.5,0.4,,"]);
        await using (var db = fixture.CreateContext(null, connection))
        {
            var peas = Reference("Пробен грах", 80, fiber: 1);
            peas.SaturatedFatPer100g = 2;
            db.FoodItems.Add(peas);
            await db.SaveChangesAsync();
            await DataFixups.RunAsync(db, default, referenceFixes: fixes);
        }

        File.Delete(fixes);
        await using var check = fixture.CreateContext(null, connection);
        (await check.FoodItems.SingleAsync()).Should().Match<FoodItem>(f => f.KcalPer100g == 81 && f.FiberPer100g == null && f.SaturatedFatPer100g == null);
    }

    [Fact]
    public async Task A_second_start_writes_nothing()
    {
        var connection = await OlderDatabaseAsync(Beef, "Raspberries, raw");
        await using (var db = fixture.CreateContext(null, connection))
        {
            var beef = await Usda(db, Beef).SingleAsync();
            var user = new AppUser { Id = Guid.NewGuid().ToString(), UserName = "cook" };
            db.Users.Add(user);
            // Лаврак has a correction that keeps its energy, so that step sees it on every start.
            db.FoodItems.AddRange(Reference(Sirene, 299, 3), Reference("Лаврак", 128));
            db.Recipes.Add(new Recipe
            {
                FoodItem = new FoodItem { Name = "Patties", OwnerUserId = user.Id, Source = FoodSource.Recipe, KcalPer100g = 248, ProteinPer100g = 17.5m, FatPer100g = 19.4m },
                UpdatedAt = DateTimeOffset.UtcNow,
                Ingredients = [new RecipeIngredient { Description = "Beef", Grams = 500, FoodItemId = beef.Id, KcalPer100g = beef.KcalPer100g, ProteinPer100g = beef.ProteinPer100g, CarbsPer100g = beef.CarbsPer100g, FatPer100g = beef.FatPer100g }],
            });
            await db.SaveChangesAsync();
        }

        var first = await StartAsync(connection);
        first.Should().Contain("reference fiber 2, recipe values 2");
        var written = await VersionsAsync(connection);
        var second = await StartAsync(connection);

        second.Should().StartWith("Startup fixups: 0 rows changed");
        (await VersionsAsync(connection)).Should().Equal(written);
        await using var check = fixture.CreateContext(null, connection);
        (await check.FoodItems.IgnoreQueryFilters().SingleAsync(f => f.Name == "Patties")).Should().Match<FoodItem>(f => f.FiberPer100g == 0 && f.SaturatedFatPer100g == 6.8m);
    }

    /// <summary>The transaction that last wrote each row; it changes on any update, even one that sets the same value.</summary>
    private async Task<List<string>> VersionsAsync(string connection)
    {
        await using var db = fixture.CreateContext(null, connection);
        return await db.Database.SqlQueryRaw<string>("""
            SELECT 'food ' || "Id" || ' ' || xmin AS "Value" FROM "FoodItems"
            UNION ALL SELECT 'ingredient ' || "Id" || ' ' || xmin FROM "RecipeIngredients"
            UNION ALL SELECT 'recipe ' || "FoodItemId" || ' ' || xmin FROM "Recipes"
            ORDER BY 1
            """).ToListAsync();
    }
}
