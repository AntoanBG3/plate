using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Plate.Web.Features.Food;

namespace Plate.Web.Tests;

/// <summary>The Search tab: plain foods first, each food once (SPEC 7 Food, Phase 11).</summary>
public class FoodSearchTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Theory]
    [InlineData("banana", "Bananas, raw")]
    [InlineData("Banana", "Bananas, raw")]
    [InlineData("oats", "Cereals, oats, regular and quick, not fortified, dry")]
    public async Task The_plain_food_comes_first_in_English(string query, string startsWith)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var results = await s.Foods.SearchForPickerAsync(query, 20, default);
        results.First().Name.Should().StartWith(startsWith);
    }

    [Fact]
    public async Task Sorting_by_protein_compares_every_match_keeps_the_words_typed_and_puts_own_foods_first()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.Db.FoodItems.Add(new() { Name = "Cheese of my own", OwnerUserId = s.UserId, Source = Plate.Core.Domain.FoodSource.Manual, KcalPer100g = 400, ProteinPer100g = 5 });
        await s.Db.SaveChangesAsync();

        var byName = await s.Foods.SearchForPickerAsync("cheese", 20, default);
        var byProtein = await s.Foods.SearchForPickerAsync("cheese", 20, default, mostProtein: true);

        static decimal Ratio(Plate.Web.Features.Food.FoodMatch f) => Plate.Core.Nutrition.FoodMath.ProteinPer100Kcal(f.Per100);
        byProtein[0].Name.Should().Be("Cheese of my own");
        byProtein.Skip(1).Select(Ratio).Should().BeInDescendingOrder();
        Ratio(byProtein[1]).Should().BeGreaterThan(byName.Max(Ratio), "the leanest cheese isn't among the twenty best names");
        byProtein.Should().OnlyContain(f => (f.Name + " " + f.NameBg).Contains("cheese", StringComparison.OrdinalIgnoreCase));
        (await s.Foods.SearchForPickerAsync("izvara", 20, default, mostProtein: true)).Should().NotBeEmpty("Bulgarian in Latin letters is read here too");
        (await s.Foods.SearchForPickerAsync("", 20, default, mostProtein: true)).Should().BeEmpty("there is nothing to sort yet");
    }

    [Fact]
    public async Task Bulgarian_typed_in_Latin_letters_finds_its_Cyrillic_products()
    {
        // QA 2026-11-24 M4: "boza" listed borage. A scanned product may have a Cyrillic name only; the seed's have both.
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.Db.FoodItems.Add(new Plate.Core.Domain.FoodItem { Name = "Щрудел", NameBg = "Щрудел", Source = Plate.Core.Domain.FoodSource.OpenFoodFacts, KcalPer100g = 300 });
        await s.Db.SaveChangesAsync();

        (await s.Foods.SearchForPickerAsync("shtrudel", 20, default)).Should().Contain(r => r.Name == "Щрудел");
        (await s.Foods.SearchForPickerAsync("boza", 20, default)).Take(5).Should().OnlyContain(r => r.NameBg!.StartsWith("Боза", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("банан", "Банани, сурови")]
    [InlineData("мандарина", "Мандарини, сурови")]
    [InlineData("кисело мляко", "Кисело мляко, пълномаслено")]
    [InlineData("кафе", "Кафе, варено / филтърно")]
    public async Task The_plain_food_comes_before_products_and_look_alikes(string query, string first)
    {
        // QA 2026-11-24 M5: "банан" listed "Банан нектар" first, "кафе" liqueurs and coffee beans, "мандарина" a
        // marinade, and "кисело мляко" twenty branded tubs before the plain food.
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var results = await s.Foods.SearchForPickerAsync(query, 20, default);
        results.First().NameBg.Should().Be(first);
    }

    [Theory]
    [InlineData("spaghetti")]
    [InlineData("спагети")]
    [InlineData("spageti")]
    public async Task An_everyday_word_starts_with_the_plain_food_it_means_and_finds_products_in_either_language(string query)
    {
        // Neither search listed plain pasta, and the English one missed every Bulgarian product.
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var results = await s.Foods.SearchForPickerAsync(query, 20, default);
        results.Take(2).Select(r => r.Name).Should().Equal("Pasta, dry, unenriched", "Pasta, cooked, unenriched, without added salt");
        results.Should().Contain(r => r.NameBg == "Спагети №6" && r.Brand == "Primo gusto");
    }

    [Fact]
    public async Task Plain_chicken_breast_comes_before_deli_slices_and_after_your_own_foods()
    {
        var userId = await fixture.CreateUserAsync();
        await using var s = new UserScope(fixture, userId);
        s.Db.FoodItems.Add(new Plate.Core.Domain.FoodItem { Name = "Chicken breast my way", OwnerUserId = userId, Source = Plate.Core.Domain.FoodSource.Manual, KcalPer100g = 150 });
        await s.Db.SaveChangesAsync();

        var results = await s.Foods.SearchForPickerAsync("chicken breast", 20, default);

        results.Take(3).Select(r => r.Name).Should().Equal("Chicken breast my way", "Chicken, breast, boneless, skinless, raw",
            "Chicken, broilers or fryers, breast, meat only, cooked, roasted");
        (await s.Foods.SearchForPickerAsync("chicken breast", 20, default, category: Plate.Core.Domain.FoodCategory.Drinks))
            .Should().NotContain(r => r.Name.StartsWith("Chicken, breast"), "the category still narrows the search");
    }

    [Theory]
    [InlineData("cheese")]
    [InlineData("rice")]
    public async Task Shop_products_get_places_that_generic_foods_alone_would_fill(string query)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var results = await s.Foods.SearchForPickerAsync(query, 20, default);
        results.Should().HaveCount(20).And.OnlyHaveUniqueItems(r => r.Id);
        results.Take(5).Should().OnlyContain(r => r.Source == "Usda");
        results.Count(r => r.Source == "OpenFoodFacts").Should().BeGreaterThanOrEqualTo(5);
        results.Where(r => r.Source == "OpenFoodFacts").Should().OnlyContain(r => r.Name.Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Shop_products_that_are_the_food_come_before_those_made_with_it()
    {
        // English puts the food last, so "Milk chocolate" started with the search and "Fresh milk 3%" didn't.
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var products = (await s.Foods.SearchForPickerAsync("milk", 20, default)).Where(r => r.Source == "OpenFoodFacts").Select(r => r.Name).ToList();
        products.Should().HaveCountGreaterThanOrEqualTo(5).And.OnlyContain(n => FoodItemService.IsTheFood(n, "milk"));
    }

    [Theory]
    [InlineData("Fresh cow's milk 3.6%", "milk", true)]
    [InlineData("Milk", "milk", true)]
    [InlineData("Milk chocolate", "milk", false)]
    [InlineData("Dark chocolate with milk", "milk", false)]
    [InlineData("Yogurt with blueberries", "yogurt", true)]
    [InlineData("Cheese chips", "cheese", false)]
    [InlineData("Rice for sarmi and pilaf", "rice", true)]
    [InlineData("100% orange juice from concentrate", "orange juice", true)]
    [InlineData("Orange and mandarin juice", "orange juice", false)]
    [InlineData("Rolled oats", "oat", true)]
    [InlineData("Quail egg", "eggs", true)]
    [InlineData("Wild berries", "berry", true)]
    [InlineData("Butter cookies", "cookie", true)]
    [InlineData("Peeled tomatoes", "tomato", true)]
    [InlineData("Fresh milk", "мляко", false)]
    [InlineData("7", "milk", false)]
    public void The_food_is_the_last_word_of_an_English_name(string name, string query, bool expected) =>
        FoodItemService.IsTheFood(name, query).Should().Be(expected);

    [Fact]
    public async Task The_plain_food_stays_when_an_earlier_one_has_its_name()
    {
        // On wizard "yogurt" means a Bulgarian reference food that shares USDA's English name.
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.Db.FoodItems.Add(new Plate.Core.Domain.FoodItem { Name = "Yogurt, plain, whole milk", NameBg = "Кисело мляко 3.6%", Source = Plate.Core.Domain.FoodSource.Reference, KcalPer100g = 62 });
        await s.Db.SaveChangesAsync();
        try
        {
            foreach (var query in new[] { "yogurt", "кисело мляко" })
                (await s.Foods.SearchForPickerAsync(query, 20, default)).First().NameBg.Should().Be("Кисело мляко 3.6%");
        }
        finally
        {
            await s.Db.FoodItems.Where(f => f.NameBg == "Кисело мляко 3.6%" && f.Source == Plate.Core.Domain.FoodSource.Reference).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task The_matcher_reads_a_product_by_its_package_name()
    {
        // The translations are for this tab: in the matcher they outranked the plain food ("grated kashkaval" became a branded one).
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        (await s.Foods.SearchForPickerAsync("kashkaval", 20, default)).Should().Contain(r => r.Name == "Kashkaval yellow cheese");
        (await s.Foods.SearchAsync("kashkaval", 120, 0.3, default, includeBrand: true)).Should().NotContain(r => r.Name == "Kashkaval yellow cheese");
        (await s.Foods.SearchAsync("кашкавал", 120, 0.3, default)).Should().Contain(r => r.Name == "Кашкавал" && r.NameBg == "Кашкавал");
    }

    [Fact]
    public async Task Two_products_of_a_brand_with_one_English_name_are_both_listed()
    {
        var tag = "zz" + Guid.NewGuid().ToString("N")[..8];
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.Db.FoodItems.AddRange(
            new Plate.Core.Domain.FoodItem { Name = $"{tag} cheese", NameBg = "Краве сирене", Brand = "Zz", Source = Plate.Core.Domain.FoodSource.OpenFoodFacts, KcalPer100g = 260 },
            new Plate.Core.Domain.FoodItem { Name = $"{tag} cheese", NameBg = "Сирене от краве мляко", Brand = "Zz", Source = Plate.Core.Domain.FoodSource.OpenFoodFacts, KcalPer100g = 290 });
        await s.Db.SaveChangesAsync();

        (await s.Foods.SearchForPickerAsync(tag, 20, default)).Should().HaveCount(2);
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
