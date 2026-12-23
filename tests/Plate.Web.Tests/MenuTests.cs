using System.Net;
using System.Text.RegularExpressions;
using FluentAssertions;
using Plate.Core.Analysis;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Core.Time;
using Plate.Web.Data;
using Plate.Web.Data.Seed;
using Plate.Web.Features.Food;
using Plate.Web.Features.Menu;
using Plate.Web.Features.Profile;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Tests;

/// <summary>The sample menu made of the app's own foods, and its page (SPEC 14.9).</summary>
public class MenuTests(PostgresFixture fixture) : IDisposable, IClassFixture<PostgresFixture>
{
    private readonly AppFactory app = new(fixture);

    public void Dispose() => app.Dispose();

    private static DateOnly Today => UserClock.Today(DateTimeOffset.UtcNow, UserProfile.DefaultTimeZoneId);

    private static async Task FillProfileAsync(UserScope s, Sex sex, int heightCm, decimal weightKg, Goal goal, decimal rate = 0.25m)
    {
        var profile = await s.Db.Profiles.SingleAsync();
        (profile.Sex, profile.HeightCm, profile.BirthYear, profile.ActivityLevel) = (sex, heightCm, Today.Year - 30, ActivityLevel.LowActive);
        (profile.Goal, profile.TargetRatePercentPerWeek) = (goal, goal == Goal.Maintain ? 0 : rate);
        await s.Db.SaveChangesAsync();
        await s.Bodyweights.SetAsync(Today, weightKg, default);
    }

    private static MenuService Menus(UserScope s)
    {
        var profiles = new ProfileService(s.Db, TimeProvider.System);
        return new(s.Db, new NutritionTargets(s.Db, new FixedCurrentUser(s.UserId), profiles, s.Bodyweights, TimeProvider.System), profiles);
    }

    [Fact]
    public void Every_food_of_the_table_is_in_the_seed_with_a_category()
    {
        var usda = File.ReadLines(UsdaSeed.DefaultPath).Skip(1).Select(UsdaSeed.ParseCsvLine).ToLookup(f => f[1], f => UsdaSeed.Category(f, 9));

        MenuFoodTable.Rows.Should().HaveCountGreaterThan(40);
        MenuFoodTable.Rows.Select(r => r.UsdaName).Should().OnlyHaveUniqueItems();
        foreach (var row in MenuFoodTable.Rows)
        {
            usda[row.UsdaName].Should().ContainSingle(row.UsdaName).Which.Should().NotBeNull(row.UsdaName);
            row.Meals.Should().NotBeEmpty();
            row.NameBg.Should().NotBeEmpty();
        }
    }

    [Theory]
    [InlineData(Sex.Female, 158, 52, Goal.Cut)]
    [InlineData(Sex.Female, 168, 65, Goal.Maintain)]
    [InlineData(Sex.Male, 180, 81, Goal.Cut)]
    [InlineData(Sex.Male, 190, 95, Goal.Bulk)]
    public async Task The_menus_are_close_to_the_persons_targets(Sex sex, int heightCm, int weightKg, Goal goal)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        await FillProfileAsync(s, sex, heightCm, weightKg, goal);
        var menus = Menus(s);

        for (var number = 0; number < 30; number++)
        {
            var page = await menus.GetAsync(number, [], default);
            var (menu, target) = (page.Menu!, page.Target!);

            menu.Totals.Kcal.Should().BeInRange(target.Kcal * 0.9m, target.Kcal * 1.1m, "menu {0}", number);
            menu.Totals.ProteinG.Should().BeInRange(target.ProteinG * 0.9m, target.ProteinG * 1.25m, "menu {0}", number);
            menu.Meals.Should().OnlyContain(m => m.Items.Count > 0);
        }

        FoodCategory[] vegetarian = [FoodCategory.Meat, FoodCategory.FishAndSeafood];
        for (var number = 0; number < 30; number++)
        {
            var page = await menus.GetAsync(number, vegetarian, default);
            page.Menu!.Meals.SelectMany(m => m.Items).Should().NotContain(i => vegetarian.Contains(i.Food.Category));
            page.Menu.Totals.Kcal.Should().BeInRange(page.Target!.Kcal * 0.9m, page.Target.Kcal * 1.1m, "menu {0}", number);
            page.Menu.Totals.ProteinG.Should().BeGreaterThan(page.Target.ProteinG * 0.8m, "menu {0}", number);
        }
    }

    [Fact]
    public async Task A_fast_cut_whose_target_is_almost_half_protein_gets_enough_of_it_too()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        await FillProfileAsync(s, Sex.Female, 160, 77, Goal.Cut, rate: 1);
        var menus = Menus(s);

        for (var number = 0; number < 30; number++)
        {
            var page = await menus.GetAsync(number, [], default);
            var (menu, target) = (page.Menu!, page.Target!);
            (target.ProteinG * 4 / target.Kcal).Should().BeGreaterThan(0.4m);
            menu.Totals.Kcal.Should().BeInRange(target.Kcal * 0.9m, target.Kcal * 1.1m, "menu {0}", number);
            menu.Totals.ProteinG.Should().BeGreaterThan(target.ProteinG * 0.9m, "menu {0}", number);
        }
    }

    [Fact]
    public async Task The_page_shows_the_menu_offers_another_and_leaves_categories_out()
    {
        var (client, userId) = await app.SignedInUserAsync();
        await using var s = new UserScope(fixture, userId);
        async Task<string> PageAsync(string path) => WebUtility.HtmlDecode(await client.GetStringAsync(path));
        (await PageAsync("/food/menu")).Should().Contain("No calorie target yet");
        await FillProfileAsync(s, Sex.Male, 180, 81, Goal.Maintain);

        var today = await PageAsync("/food/menu");
        today.Should().Contain("data-menu-meal=\"Breakfast\"").And.Contain("data-menu-total").And.Contain($"href=\"/food/menu?number={Today.DayNumber + 1}\"");
        static string Foods(string html) => string.Join(";", Regex.Matches(html, "data-category=\"\\w+\">.*?</div>", RegexOptions.Singleline).Select(m => m.Value));
        Foods(await PageAsync("/food/menu")).Should().NotBeEmpty().And.Be(Foods(today), "the day's menu stays the same when the page is opened again");
        (await PageAsync("/food")).Should().Contain("href=\"/food/menu\"");

        var without = await PageAsync("/food/menu?number=3&without=Meat&without=FishAndSeafood&without=Vegetables");
        without.Should().NotContain("data-category=\"Meat\"").And.NotContain("data-category=\"FishAndSeafood\"");
        without.Should().Contain("data-category=\"Vegetables\"", "only the categories on the page can be left out");
        without.Should().Contain("/food/menu?number=4&without=Meat&without=FishAndSeafood\"");
    }

    [Fact]
    public void The_target_is_the_protein_aim_the_middle_of_the_fat_range_and_the_rest_from_carbs()
    {
        // 2000 kcal, 150 g protein, fat 40 to 80: 60 g fat are 540 kcal, protein 600, which leaves 860 kcal or 215 g carbs.
        var macros = new MacroTarget(80, 128, 150, 40, 80, 170, 260, 28, 22, 25, false);
        MenuTarget.From(2000, macros).Should().Be(new MenuTarget(2000, 150, 215, 60));
    }
}
