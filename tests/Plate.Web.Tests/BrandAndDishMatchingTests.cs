using FluentAssertions;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Web.Features.Food;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Tests;

/// <summary>Brands however they are written, common dishes, and words that say nothing about the food (SPEC 6.1), on the seeded catalogue without the decision model.</summary>
public class BrandAndDishMatchingTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    /// <summary>The Bulgarian and English names of the food the ranking picks, or "estimate".</summary>
    private static async Task<string> MatchAsync(UserScope s, string english, string original)
    {
        s.MatchDecider.Enabled = false;
        var item = new ParsedFoodItem(english, original, 100, FoodState.NotApplicable, null, null, new Per100g(999, 0, 0, 0));
        var row = (await s.Matcher.ResolveAsync(original, [item], default)).Single();
        return row.FoodItemId is { } id
            ? await s.Db.FoodItems.Where(f => f.Id == id).Select(f => f.NameBg + " | " + f.Name).SingleAsync()
            : "estimate";
    }

    [Theory]
    [InlineData("cabbage rolls", "сарми", "Зелеви сарми с кайма и ориз | *")]
    [InlineData("stuffed cabbage rolls with minced meat", "зелеви сърми с кайма", "Зелеви сарми с кайма и ориз | *")]
    [InlineData("pork with cabbage", "свинско със зеле", "Свинско със зеле и ориз | *")]
    [InlineData("roasted chicken with potatoes", "пиле с картофи на фурна", "Пиле с картофи | *")]
    [InlineData("pumpkin pastry", "тиквеник", "Тиквеник | *")]
    [InlineData("pancakes with chocolate", "палачинки с шоколад", "Палачинка с течен шоколад | *")]
    [InlineData("panagyurishte-style eggs", "яйца по панагюрски", "Яйца по панагюрски | *")]
    public async Task A_common_dish_has_a_food_of_its_own(string english, string original, string expected)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        (await MatchAsync(s, english, original)).Should().Match(expected);
    }
}
