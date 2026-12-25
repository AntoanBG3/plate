using FluentAssertions;

namespace Plate.Web.Tests;

/// <summary>The Search tab: plain foods first, each food once (SPEC 7 Food, Phase 11).</summary>
public class FoodSearchTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Theory]
    [InlineData("banana", "Bananas, raw")]
    [InlineData("Banana", "Bananas, raw")]
    [InlineData("oats", "Oats")]
    public async Task A_food_whose_name_starts_with_the_search_comes_first(string query, string startsWith)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var results = await s.Foods.SearchForPickerAsync(query, 20, default);
        results.First().Name.Should().StartWith(startsWith);
    }

    [Fact]
    public async Task Bulgarian_typed_in_Latin_letters_finds_its_Cyrillic_products()
    {
        // QA 2026-11-24 M4: the "Боза" products have Cyrillic names only.
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var results = await s.Foods.SearchForPickerAsync("boza", 20, default);
        results.Should().NotBeEmpty().And.Contain(r => r.Name.StartsWith("Боза", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("банан", "Банани, сурови")]
    [InlineData("мандарина", "Мандарини, сурови")]
    [InlineData("кисело мляко", "Кисело мляко")]
    [InlineData("кафе", "Кафе, варено / филтърно")]
    public async Task The_plain_food_comes_before_products_and_look_alikes(string query, string first)
    {
        // QA 2026-11-24 M5: "банан" listed "Банан нектар" first, "кафе" liqueurs and coffee beans, "мандарина" a
        // marinade, and "кисело мляко" twenty branded tubs before the plain food.
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var results = await s.Foods.SearchForPickerAsync(query, 20, default);
        results.First().NameBg.Should().Be(first);
    }

    [Fact]
    public async Task Plain_rice_comes_before_rice_crackers_and_flour()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var results = await s.Foods.SearchForPickerAsync("rice", 20, default);
        results.Take(5).Should().OnlyContain(r => r.Name.StartsWith("Rice,"));
    }

    [Fact]
    public async Task Espresso_comes_before_coffee_liqueur_and_a_marinade_after_the_mandarins()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var coffee = (await s.Foods.SearchForPickerAsync("кафе", 20, default)).Select(r => r.NameBg).ToList();
        coffee.IndexOf("Кафе еспресо").Should().BeGreaterThanOrEqualTo(0).And.BeLessThan(coffee.FindIndex(n => n!.StartsWith("Кафе ликьор")));

        var mandarins = (await s.Foods.SearchForPickerAsync("мандарина", 20, default)).Select(r => r.NameBg ?? r.Name).ToList();
        var marinade = mandarins.FindIndex(n => n.Contains("марина") && !n.Contains("мандарин"));
        if (marinade >= 0) marinade.Should().BeGreaterThan(mandarins.FindLastIndex(n => n.StartsWith("Мандарин")));
    }

    [Fact]
    public async Task The_same_food_from_two_sources_is_listed_once()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var results = await s.Foods.SearchForPickerAsync("banana", 20, default);
        results.Count(r => r.Name == "Bananas, raw").Should().Be(1);
    }

    [Fact]
    public async Task A_food_counted_in_pieces_starts_at_one_piece_without_a_serving()
    {
        // QA 2026-11-24 L5: a Snickers, a banana and a mandarin all started at 100 g in Search.
        await using var app = new AppFactory(fixture);
        var (client, _) = await app.SignedInClientAsync();
        var tag = Guid.NewGuid().ToString("N")[..8];
        await using (var db = fixture.CreateContext(null))
        {
            db.FoodItems.Add(new Plate.Core.Domain.FoodItem { Name = $"Zzbar {tag}", Source = Plate.Core.Domain.FoodSource.Usda, KcalPer100g = 490, ProteinPer100g = 7, CarbsPer100g = 60, FatPer100g = 24, PieceGrams = 50 });
            await db.SaveChangesAsync();
        }

        var html = await client.GetStringAsync($"/food/add?date=2026-09-28&meal=Lunch&tab=search&q=Zzbar%20{tag}");

        html.Should().Contain("name=\"grams\" value=\"50\"");
    }

    [Theory]
    [InlineData("&q=Zzoil%20")]
    [InlineData("&category=FatsAndOils&q=")]
    public async Task Oil_starts_at_a_spoonful(string search)
    {
        // Both ways to list foods: by name and a category's first ones.
        await using var app = new AppFactory(fixture);
        var (client, _) = await app.SignedInClientAsync();
        var tag = search.EndsWith("%20") ? Guid.NewGuid().ToString("N")[..8] : "";
        await using (var db = fixture.CreateContext(null))
        {
            db.FoodItems.Add(new Plate.Core.Domain.FoodItem { Name = $"Zzoil {tag}", Source = Plate.Core.Domain.FoodSource.Usda, Category = Plate.Core.Domain.FoodCategory.FatsAndOils, KcalPer100g = 884, FatPer100g = 100 });
            await db.SaveChangesAsync();
        }

        var html = await client.GetStringAsync($"/food/add?date=2026-09-28&meal=Lunch&tab=search{search}{tag}");

        html.Should().Contain("name=\"grams\" value=\"15\"").And.NotContain("name=\"grams\" value=\"100\"");
    }

    [Fact]
    public async Task The_search_tab_lists_your_foods_and_the_database_apart()
    {
        await using var app = new AppFactory(fixture);
        var (client, userId) = await app.SignedInUserAsync();
        await using (var db = fixture.CreateContext(userId))
        {
            db.FoodItems.Add(new Plate.Core.Domain.FoodItem { Name = "Banana of my own", OwnerUserId = userId, Source = Plate.Core.Domain.FoodSource.Manual, KcalPer100g = 90 });
            await db.SaveChangesAsync();
        }

        var html = await client.GetStringAsync("/food/add?date=2026-09-28&meal=Lunch&tab=search&q=banana");
        html.Should().MatchRegex("(?s)Your foods.*Banana of my own.*Food database.*Banana");
        html.Should().Contain("id=\"search-results\"").And.Contain("hx-trigger=\"input changed delay:300ms");
    }
}
