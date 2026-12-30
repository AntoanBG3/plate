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
    [InlineData("Biscoff spread", "biscoff spread", "Крем за мазане Lotus Biscoff | *")] // the brand comes after "за"
    [InlineData("Twix bar", "twix", "Бисквити Twix | *")] // and the spread of the same name stays behind the bar
    [InlineData("dark chocolate, Toblerone", "dark toblerone", "Черен шоколад Toblerone * | *")] // known by its Bulgarian package name
    [InlineData("Milka chocolate", "шоколад милка", "*Milka*")] // a brand in Cyrillic
    [InlineData("Snickers bar", "сникърс", "*SNICKERS*")]
    [InlineData("Nutella hazelnut spread", "течен шоколад нутела", "Течен шоколад Nutella | *")]
    public async Task A_brand_is_found_however_it_is_written(string english, string original, string expected)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        (await MatchAsync(s, english, original)).Should().Match(expected);
    }

    [Theory]
    [InlineData("homemade pitka bread", "домашна питка", "* | Rolls, hamburger or hotdog, plain")]
    [InlineData("homemade eggs", "домашни яйца", "* | Egg, whole, raw, fresh")]
    [InlineData("cookies, homemade", "homemade cookies", "* | Cookies, butter, commercially prepared, enriched")]
    [InlineData("white bread slice", "филия", "* | Bread, white, commercially prepared")]
    [InlineData("muscovado sugar", "захар мусковадо", "* | Sugars, brown")]
    [InlineData("dark chocolate", "натурален шоколад", "* | Chocolate, dark, 45- 59% cacao solids")] // here the word does say which
    [InlineData("homemade salad", "домашна салата", "estimate")] // and a vague word stays vague
    [InlineData("natural fruit", "натурални плодове", "estimate")]
    public async Task Home_made_and_natural_do_not_hide_the_food(string english, string original, string expected)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        (await MatchAsync(s, english, original)).Should().Match(expected);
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

    [Fact]
    public async Task A_name_with_every_word_comes_before_a_shorter_dish()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.Db.FoodItems.Add(new FoodItem { Name = "Cream of potato soup", NameBg = "Картофена крем супа", Source = FoodSource.Reference, KcalPer100g = 109, Brand = "Кухня", Category = FoodCategory.Dishes });
        await s.Db.SaveChangesAsync();

        // With a typo in the Bulgarian the English decides, and "Potato soup" lacks a word the user wrote.
        (await MatchAsync(s, "potato cream soup", "каттофена крем супа")).Should().StartWith("Картофена крем супа");
    }

    [Theory]
    [InlineData("kebapche", "kebap4eta")]
    [InlineData("kebapche", "кебапче")]
    [InlineData("lukanka, dry cured sausage", "lukanka")]
    [InlineData("lukanka sausage", "луканкова наденица")]
    [InlineData("minced meat", "кайма")]
    public async Task A_food_is_not_the_dish_it_is_served_in(string english, string original)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        (await MatchAsync(s, english, original)).Should().NotMatchRegex("Хот дог|Сандвич|Палачинка|Принцеса|Лазаня|сарми");
    }

    [Fact]
    public async Task A_dish_whose_translation_starts_with_what_is_in_it_keeps_its_own_name()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.Db.FoodItems.Add(new FoodItem { Name = "Potatoes baked with minced meat (moussaka)", NameBg = "Мусака", Source = FoodSource.Reference, KcalPer100g = 130 });
        await s.Db.SaveChangesAsync();

        (await MatchAsync(s, "moussaka", "мусака")).Should().StartWith("Мусака | Potatoes");
    }
}
