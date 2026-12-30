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
    [InlineData("dark chocolate, Toblerone", "тъмен тоблерон", "Черен шоколад Toblerone * | *")]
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
    [InlineData("natural skyr", "натурален скир", "*атурален*")]
    [InlineData("homemade brownie", "домашно брауни", "Брауни, домашно | *")]
    [InlineData("homemade French dressing", "домашен френски дресинг", "Френски дресинг, домашен | *")]
    [InlineData("homemade hummus", "домашен хумус", "Хумус, домашен | *")] // also beside an everyday word
    [InlineData("homemade pumpkin pastry", "домашен тиквеник", "Тиквеник | *")] // no home-made one, so the plain one
    [InlineData("homemade lasagna", "домашна лазаня", "Лазаня с кайма, домашна | *")]
    public async Task A_food_that_is_home_made_or_natural_by_name_comes_before_the_plain_one(string english, string original, string expected)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        (await MatchAsync(s, english, original)).Should().Match(expected);
    }

    [Theory]
    [InlineData("sliced homemade bread", "нарязан домашен хляб", "* | Bread, white, commercially prepared")]
    [InlineData("chopped homemade salad", "нарязана домашна салата", "estimate")]
    [InlineData("sliced homemade pumpkin pastry", "нарязан домашен тиквеник", "Тиквеник | *")]
    [InlineData("sliced homemade hummus", "нарязан домашен хумус", "Хумус, домашен | *")]
    public async Task A_cutting_word_and_home_made_together_are_both_left_out(string english, string original, string expected)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        (await MatchAsync(s, english, original)).Should().Match(expected);
    }

    [Theory]
    [InlineData("Домашна салата", "homemade salad", "домашна салата")]
    [InlineData("Домашни яйца", "homemade eggs", "домашни яйца")]
    [InlineData("Домашна лютеница", "homemade lyutenitsa", "домашна лютеница")]
    [InlineData("Домашна салата", "homemade salad", "domashna salata")]
    [InlineData("Тиквеник", "pumpkin pastry", "тиквеник")] // the shared dish has the same name
    [InlineData("Тиквеник", "homemade pumpkin pastry", "домашен тиквеник")]
    [InlineData("Тиквеник", "sliced homemade pumpkin pastry", "нарязан домашен тиквеник")]
    [InlineData("Нарязан тиквеник", "sliced pumpkin pastry", "нарязан тиквеник")]
    public async Task The_accounts_own_food_of_exactly_that_name_wins(string own, string english, string original)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        await using var other = new UserScope(fixture, await fixture.CreateUserAsync());
        var mine = await s.Foods.CreateManualAsync(own, null, new Per100g(123, 1, 2, 3), null, share: false, default);
        var item = new ParsedFoodItem(english, original, 100, FoodState.NotApplicable, null, null, new Per100g(999, 0, 0, 0));

        foreach (var withDecider in new[] { false, true })
        {
            s.MatchDecider.Enabled = withDecider;
            var row = (await s.Matcher.ResolveAsync(original, [item], default)).Single();
            (row.FoodItemId, row.Confidence).Should().Be((mine.Id, Confidence.High));
        }

        s.MatchDecider.Calls.Should().BeEmpty("there is nothing to ask");
        other.MatchDecider.Enabled = false;
        (await other.Matcher.ResolveAsync(original, [item], default)).Single().FoodItemId.Should().NotBe(mine.Id);
    }

    [Theory]
    // Said to be cooked, so the raw or dry food of that name isn't what was eaten.
    [InlineData("Пилешко филе", "grilled chicken breast", "пилешко филе", FoodState.Cooked, "на скара", false)]
    [InlineData("Пилешко филе", "chicken breast", "пилешко филе", FoodState.Cooked, null, false)]
    [InlineData("Ориз", "boiled rice", "ориз", FoodState.Cooked, "сварен", false)]
    [InlineData("Картофи", "fried potatoes", "картофи", FoodState.Cooked, "пържени", false)]
    [InlineData("Яйца", "fried eggs", "яйца", FoodState.Cooked, "пържени", false)]
    // The parser's own guess at the state, cutting, or a preparation the food's name has too, change nothing.
    [InlineData("Пилешко филе", "chicken breast", "пилешко филе", FoodState.Raw, null, true)]
    [InlineData("Ориз", "rice", "ориз", FoodState.Cooked, null, true)]
    [InlineData("Кашкавал", "kashkaval", "кашкавал", FoodState.NotApplicable, "настърган", true)]
    [InlineData("Картофи на фурна", "roasted potatoes", "картофи на фурна", FoodState.Cooked, "на фурна", true)]
    [InlineData("Пилешко филе на скара", "grilled chicken breast", "пилешко филе на скара", FoodState.Cooked, "grilled", true)]
    [InlineData("Пиле с картофи", "chicken with potatoes", "пиле с картофи", FoodState.Cooked, null, true)]
    public async Task An_own_food_of_that_name_gives_way_to_a_preparation_it_does_not_have(string own, string english, string original, FoodState state, string? preparation, bool wins)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Enabled = false;
        var mine = await s.Foods.CreateManualAsync(own, null, new Per100g(own == "Ориз" ? 355 : 123, 1, 2, 3), null, share: false, default);
        var item = new ParsedFoodItem(english, original, 100, state, preparation, null, new Per100g(999, 0, 0, 0));

        ((await s.Matcher.ResolveAsync(original, [item], default)).Single().FoodItemId == mine.Id).Should().Be(wins);
    }

    [Fact]
    public async Task An_own_food_whose_name_says_more_does_not_take_over_a_dish()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        await s.Foods.CreateManualAsync("Тиквеник без захар", null, new Per100g(123, 1, 2, 3), null, share: false, default);

        (await MatchAsync(s, "pumpkin pastry", "тиквеник")).Should().StartWith("Тиквеник | ");
    }

    [Fact]
    public async Task Natural_chocolate_with_something_in_it_is_not_milk_chocolate()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        (await MatchAsync(s, "dark chocolate with hazelnuts", "натурален шоколад с лешници")).Should().NotContainEquivalentOf("млеч").And.NotContainEquivalentOf("milk");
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

    [Theory]
    [InlineData("мусака")]
    [InlineData("moussaka")]
    public async Task A_dish_whose_translation_starts_with_what_is_in_it_keeps_its_own_name(string typed)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.Db.FoodItems.Add(new FoodItem { Name = "Potatoes baked with minced meat (moussaka)", NameBg = "Мусака", Source = FoodSource.Reference, KcalPer100g = 130 });
        await s.Db.SaveChangesAsync();

        (await MatchAsync(s, "moussaka", typed)).Should().StartWith("Мусака | Potatoes");
    }
}
