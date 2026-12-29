using System.Text.Json.Nodes;
using FluentAssertions;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Web.Data.Seed;
using Plate.Web.Features;
using Plate.Web.Features.Food;
using Plate.Web.Integrations;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Tests;

public class NutritionTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static readonly DateOnly Day = new(2026, 10, 2);

    private static ParsedFoodItem Parsed(string name, decimal grams, FoodState state) =>
        new(name, name, grams, state, null, null, new Per100g(999, 0, 0, 0));

    [Fact]
    public void A_barcode_with_impossible_nutrition_is_not_available_to_cache()
    {
        var product = JsonNode.Parse("""
            {"product_name":"Oil","nutriments":{"energy-kcal_100g":940,"proteins_100g":0,"carbohydrates_100g":0,"fat_100g":100}}
            """)!;

        OpenFoodFactsClient.ReadProduct(product, "96385074").Should().BeNull();
    }

    [Fact]
    public async Task Usda_subset_is_imported_once()
    {
        await using var db = fixture.CreateContext(null);
        var count = await db.FoodItems.IgnoreQueryFilters().CountAsync(f => f.Source == FoodSource.Usda);
        count.Should().BeGreaterThan(7000);

        await UsdaSeed.SeedAsync(db, UsdaSeed.DefaultPath, default);
        (await db.FoodItems.IgnoreQueryFilters().CountAsync(f => f.Source == FoodSource.Usda)).Should().Be(count);
    }

    [Fact]
    public async Task Parsed_foods_take_their_numbers_from_the_matching_database_food()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        var items = await s.Matcher.ResolveAsync("",
        [
            Parsed("chicken breast", 200, FoodState.Raw),
            Parsed("white rice", 150, FoodState.Cooked),
            Parsed("banana", 120, FoodState.NotApplicable),
        ], default);

        items[0].MatchedName.Should().Contain("Chicken").And.Contain("breast").And.Contain("raw");
        items[0].Per100.Kcal.Should().BeInRange(100, 140);
        items[1].MatchedName.Should().Contain("Rice").And.Contain("cooked");
        items[1].Per100.Kcal.Should().BeInRange(110, 150);
        items[2].MatchedName.Should().StartWith("Bananas, raw");
        items.Should().OnlyContain(i => i.Confidence != Confidence.Low, "all three are in the USDA data");

        var potatoes = (await s.Matcher.ResolveAsync("", [Parsed("potatoes, boiled", 200, FoodState.Cooked)], default)).Single();
        potatoes.MatchedName.Should().Contain("Potatoes").And.NotContain(", skin,", "the skin on its own is not what \"potatoes\" means");
    }

    [Fact]
    public async Task Food_typed_in_Bulgarian_matches_the_Bulgarian_food_of_that_name()
    {
        var tag = Guid.NewGuid().ToString("N")[..6];
        int soupId;
        await using (var db = fixture.CreateContext(null))
        {
            var soup = new FoodItem { Name = $"Bean soup {tag}", NameBg = $"Боб чорба {tag}", Source = FoodSource.Reference, KcalPer100g = 80, ProteinPer100g = 4.5m, CarbsPer100g = 10, FatPer100g = 2.5m };
            db.FoodItems.AddRange(soup, new FoodItem
            {
                Name = $"Пилешко месо от растителен произход {tag}", NameBg = $"Пилешко месо от растителен произход {tag}",
                Source = FoodSource.OpenFoodFacts, Barcode = "20" + Random.Shared.NextInt64(10_000_000_000, 99_999_999_999), KcalPer100g = 220, ProteinPer100g = 20,
            });
            await db.SaveChangesAsync();
            soupId = soup.Id;
        }

        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var items = await s.Matcher.ResolveAsync("",
        [
            new ParsedFoodItem("bean soup", $"боб чорба {tag}", 400, FoodState.NotApplicable, null, null, new Per100g(60, 4, 8, 1)),
            new ParsedFoodItem("chicken breast, skinless", $"пилешко месо {tag}", 150, FoodState.Cooked, null, null, new Per100g(165, 31, 0, 3.6m)),
        ], default);

        items[0].FoodItemId.Should().Be(soupId, "the Bulgarian dish beats USDA's condensed bean with bacon soup");
        items[1].MatchedName.Should().NotContain("растителен", "a plant-based substitute is not chicken");
    }

    [Fact]
    public async Task Unmatched_foods_fall_back_to_the_ai_estimate_with_low_confidence()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        var item = (await s.Matcher.ResolveAsync("", [new ParsedFoodItem("zzqx florp", "zzqx florp", 50, FoodState.NotApplicable, null, null, new Per100g(300, 10, 10, 1))], default)).Single();

        item.FoodItemId.Should().BeNull();
        item.Confidence.Should().Be(Confidence.Low);
        item.Per100.Kcal.Should().Be(300);
        item.Notes.Should().Contain(n => n.Format.Contains("don't add up"));
    }

    [Fact]
    public async Task Barcode_lookups_are_cached_as_shared_foods()
    {
        await using var a = new UserScope(fixture, await fixture.CreateUserAsync());
        const string code = "4006381333931";
        a.FoodDatabase.Products[code] = new ProductLookup(LookupStatus.Found,
            new ProductInfo(code, "Skyr", "Test dairy", new Per100g(63, 11, 4, 0.2m), 150));

        var first = await a.Foods.LookupBarcodeAsync(code, default);
        var again = await a.Foods.LookupBarcodeAsync(code, default);

        first.Item!.Id.Should().Be(again.Item!.Id);
        a.FoodDatabase.Lookups.Should().Be(1, "the second scan is served from the cache");

        await using var b = new UserScope(fixture, await fixture.CreateUserAsync());
        (await b.Foods.LookupBarcodeAsync(code, default)).Item!.Name.Should().Be("Skyr");
        b.FoodDatabase.Lookups.Should().Be(0, "the other user sees the shared cache too");

        await a.Invoking(x => x.Foods.LookupBarcodeAsync("123", default)).Should().ThrowAsync<ValidationException>();
    }

    [Fact]
    public async Task Two_scans_of_a_new_product_at_once_store_it_once()
    {
        await using var a = new UserScope(fixture, await fixture.CreateUserAsync());
        await using var b = new UserScope(fixture, await fixture.CreateUserAsync());
        var product = new ProductInfo("4000417025005", "Skyr", "Milbona", new Per100g(63, 11, 4, 0.2m), 150);
        // The first scan's row is stored but not committed: the second doesn't see it, and waits on the index for it.
        await using var first = await a.Db.Database.BeginTransactionAsync();
        var stored = await a.Foods.CacheAsync(product, default);
        var second = b.Foods.CacheAsync(product, default);
        await fixture.WaitForLockAsync();
        await first.CommitAsync();

        (await second).Id.Should().Be(stored.Id);
    }

    [Fact]
    public async Task Refreshing_keeps_the_name_a_user_gave_a_product_without_one()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        const string code = "4012345678901";
        s.FoodDatabase.Products[code] = new ProductLookup(LookupStatus.Found, new ProductInfo(code, "Milbona 200 g", "Milbona", new Per100g(98, 11.5m, 2.8m, 4.5m), 200, Unnamed: true));
        var cached = (await s.Foods.LookupBarcodeAsync(code, default)).Item!;
        await s.Foods.NameUnnamedAsync(cached, "Извара с ягоди", default);

        var refreshed = (await s.Foods.RefreshOpenFoodFactsAsync(code, default)).Item!;

        (refreshed.Name, refreshed.Unnamed).Should().Be(("Извара с ягоди", false));
    }

    [Fact]
    public async Task Refreshing_a_cached_open_food_facts_barcode_updates_localized_names_without_touching_manual_items()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        const string code = "99999995"; // a coupon prefix, so never a product in the seed
        s.FoodDatabase.Products[code] = new ProductLookup(LookupStatus.Found,
            new ProductInfo(code, "Fiocchi di latte", "Milbona", new Per100g(98, 11.5m, 2.8m, 4.5m), 200));
        var cached = (await s.Foods.LookupBarcodeAsync(code, default)).Item!;
        cached.Name.Should().Be("Fiocchi di latte");
        cached.NameBg.Should().BeNull();

        s.FoodDatabase.Products[code] = new ProductLookup(LookupStatus.Found,
            new ProductInfo(code, "Cottage cheese", "Milbona", new Per100g(98, 11.5m, 2.8m, 4.5m), 200, NameBg: "Зърнесто прясно сирене"));
        var refreshed = await s.Foods.RefreshOpenFoodFactsAsync(code, default);

        refreshed.Updated.Should().BeTrue();
        refreshed.OldName.Should().Be("Fiocchi di latte");
        refreshed.Item!.Id.Should().Be(cached.Id);
        refreshed.Item.Name.Should().Be("Cottage cheese");
        refreshed.Item.NameBg.Should().Be("Зърнесто прясно сирене");

        const string manualCode = "5901234123457";
        await s.Foods.CreateManualAsync("Manual milk", manualCode, new Per100g(60, 3.2m, 4.8m, 3.2m), 200, share: true, default);
        var act = () => s.Foods.RefreshOpenFoodFactsAsync(manualCode, default);
        await act.Should().ThrowAsync<ValidationException>();
    }

    [Fact]
    public async Task Manual_foods_are_private_unless_they_have_a_barcode()
    {
        await using var a = new UserScope(fixture, await fixture.CreateUserAsync());
        await using var b = new UserScope(fixture, await fixture.CreateUserAsync());
        var per100 = new Per100g(250, 10, 30, 10);

        var secret = await a.Foods.CreateManualAsync("Grandma's banitsa qwv", null, per100, null, share: false, default);
        var shared = await a.Foods.CreateManualAsync("Local yoghurt qwv", "96385074", per100, 400, share: true, default);

        await b.Invoking(x => x.Foods.GetAsync(secret.Id, default)).Should().ThrowAsync<NotFoundException>();
        (await b.Foods.GetAsync(shared.Id, default)).Barcode.Should().Be("96385074");
        (await b.Foods.SearchAsync("banitsa qwv", 10, 0.3, default)).Should().NotContain(f => f.Id == secret.Id);
        (await a.Foods.SearchAsync("banitsa qwv", 10, 0.3, default)).Should().Contain(f => f.Id == secret.Id && f.Own);
    }

    [Fact]
    public async Task Entries_store_totals_and_rescale_when_grams_change()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        await s.FoodLog.AddAsync([new NewEntry(Day, Meal.Lunch, "Chicken", 200, new Per100g(120, 22.5m, 0, 2.6m), null, EntrySource.Manual)], default);
        var entry = (await s.FoodLog.DayAsync(Day, default)).Entries.Single();

        (entry.Kcal, entry.ProteinG, entry.FatG).Should().Be((240m, 45m, 5.2m));

        await s.FoodLog.UpdateAsync(entry.Id, "Chicken breast", 100, Meal.Dinner, default);
        s.Db.ChangeTracker.Clear();
        var updated = await s.FoodLog.GetAsync(entry.Id, default);
        (updated.Kcal, updated.ProteinG, updated.Meal).Should().Be((120m, 22.5m, Meal.Dinner));

        await s.Invoking(x => x.FoodLog.AddAsync([new NewEntry(Day, Meal.Lunch, "Huge", 5000, new Per100g(100, 1, 1, 1), null, EntrySource.Manual)], default))
            .Should().ThrowAsync<ValidationException>();
    }

    [Fact]
    public async Task Copying_a_meal_copies_only_that_meal_from_the_day_before()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var yesterday = Day.AddDays(-1);
        await s.FoodLog.AddAsync(
        [
            new NewEntry(yesterday, Meal.Breakfast, "Oats", 80, new Per100g(380, 13, 60, 7), null, EntrySource.Manual),
            new NewEntry(yesterday, Meal.Breakfast, "Milk", 250, new Per100g(64, 3.4m, 4.8m, 3.6m), null, EntrySource.Manual),
            new NewEntry(yesterday, Meal.Dinner, "Steak", 200, new Per100g(250, 26, 0, 15), null, EntrySource.Manual),
        ], default);

        (await s.FoodLog.CopyMealAsync(yesterday, Day, Meal.Breakfast, default)).Should().Be(2);

        var today = await s.FoodLog.DayAsync(Day, default);
        today.Entries.Select(e => e.Description).Should().BeEquivalentTo(["Oats", "Milk"]);
        today.Totals.Kcal.Should().Be(304 + 160);
    }

    [Fact]
    public async Task A_meal_can_come_from_any_day_and_from_another_meal()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var per100 = new Per100g(100, 10, 10, 1);
        NewEntry Entry(int daysAgo, Meal meal, string name, decimal grams = 100) => new(Day.AddDays(-daysAgo), meal, name, grams, per100, null, EntrySource.Manual);
        await s.FoodLog.AddAsync(
        [
            Entry(61, Meal.Lunch, "Too long ago"), Entry(9, Meal.Lunch, "Soup"), Entry(9, Meal.Lunch, "Bread", 50),
            Entry(2, Meal.Lunch, "Salad"), Entry(2, Meal.Dinner, "Moussaka", 350), Entry(0, Meal.Lunch, "Already here"),
        ], default);

        var latest = await s.FoodLog.MealsToCopyAsync(Day, Meal.Lunch, null, default);
        latest.Select(m => (m.Date, m.Meal)).Should().Equal((Day.AddDays(-2), Meal.Lunch), (Day.AddDays(-9), Meal.Lunch));
        latest[1].Foods.Should().Equal("Soup", "Bread");
        latest[1].Kcal.Should().Be(150);
        (await s.FoodLog.MealsToCopyAsync(Day, Meal.Lunch, Day.AddDays(-2), default)).Select(m => m.Meal).Should().Equal(Meal.Lunch, Meal.Dinner);
        (await s.FoodLog.MealsToCopyAsync(Day, Meal.Lunch, Day.AddDays(-61), default)).Should().ContainSingle("a chosen day can be any day");
        (await s.FoodLog.MealsToCopyAsync(Day, Meal.Lunch, Day, default)).Should().BeEmpty("a meal isn't offered to itself");

        (await s.FoodLog.CopyMealAsync(Day.AddDays(-2), Day, Meal.Lunch, default, Meal.Dinner)).Should().Be(1);
        (await s.FoodLog.CopyMealAsync(Day, Day, Meal.Lunch, default)).Should().Be(0, "that would double the meal");

        var today = await s.FoodLog.DayAsync(Day, default);
        today.For(Meal.Lunch).Select(e => (e.Description, e.Kcal)).Should().Equal(("Already here", 100m), ("Moussaka", 350m));
        today.For(Meal.Dinner).Should().BeEmpty("last night's dinner is today's lunch");
    }

    [Fact]
    public async Task Recents_rank_by_frequency_and_remember_the_last_amount()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var per100 = new Per100g(100, 10, 10, 1);
        await s.FoodLog.AddAsync(
        [
            new NewEntry(Day.AddDays(-3), Meal.Snack, "Skyr", 150, per100, null, EntrySource.Manual),
            new NewEntry(Day.AddDays(-2), Meal.Snack, "Skyr", 170, per100, null, EntrySource.Manual),
            new NewEntry(Day.AddDays(-1), Meal.Snack, "Apple", 180, per100, null, EntrySource.Manual),
            new NewEntry(Day.AddDays(-40), Meal.Snack, "Old thing", 100, per100, null, EntrySource.Manual),
        ], default);

        var recents = await s.FoodLog.RecentsAsync(Day, Meal.Lunch, default);

        recents.Select(r => r.Description).Should().Equal("Skyr", "Apple");
        recents[0].LastGrams.Should().Be(170);
        recents[0].Per100.Kcal.Should().Be(100);
    }

    [Fact]
    public async Task Users_cannot_see_or_change_each_others_food_entries()
    {
        await using var b = new UserScope(fixture, await fixture.CreateUserAsync());
        await b.FoodLog.AddAsync([new NewEntry(Day, Meal.Lunch, "B's lunch", 300, new Per100g(150, 10, 10, 5), null, EntrySource.Manual)], default);
        var entryId = (await b.FoodLog.DayAsync(Day, default)).Entries.Single().Id;

        await using var a = new UserScope(fixture, await fixture.CreateUserAsync());
        (await a.FoodLog.DayAsync(Day, default)).Entries.Should().BeEmpty();
        await a.Invoking(x => x.FoodLog.GetAsync(entryId, default)).Should().ThrowAsync<NotFoundException>();
        await a.Invoking(x => x.FoodLog.UpdateAsync(entryId, "mine", 1, Meal.Snack, default)).Should().ThrowAsync<NotFoundException>();
        await a.Invoking(x => x.FoodLog.DeleteAsync(entryId, default)).Should().ThrowAsync<NotFoundException>();
        (await a.FoodLog.CopyMealAsync(Day, Day.AddDays(1), Meal.Lunch, default)).Should().Be(0);
        (await a.FoodLog.MealsToCopyAsync(Day.AddDays(1), Meal.Lunch, Day, default)).Should().BeEmpty();
        (await a.FoodLog.RecentsAsync(Day, Meal.Lunch, default)).Should().BeEmpty();

        b.Db.ChangeTracker.Clear();
        (await b.FoodLog.GetAsync(entryId, default)).Description.Should().Be("B's lunch");
    }
}

public class IntegrationParsingTests
{
    private static JsonNode Response(string json) =>
        new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["message"] = new JsonObject { ["role"] = "assistant", ["content"] = json } }) };

    [Fact]
    public void Parsed_items_are_read_and_impossible_ones_skipped()
    {
        var result = OpenRouterFoodParser.Read(Response("""
            {"items":[
              {"nameEn":"chicken breast","nameOriginal":"пилешко филе","grams":200,"state":"raw","preparation":"grilled","assumption":null,
               "kcalPer100g":120,"proteinPer100g":22.5,"carbsPer100g":0,"fatPer100g":2.6},
              {"nameEn":"rice","nameOriginal":"rice","grams":5000,"state":"cooked","kcalPer100g":130,"proteinPer100g":2.7,"carbsPer100g":28,"fatPer100g":0.3}
            ]}
            """), "google/gemini-3.5-flash-lite");

        result.Model.Should().Be("google/gemini-3.5-flash-lite");
        result.Items.Should().ContainSingle();
        result.Items[0].Should().BeEquivalentTo(new ParsedFoodItem("chicken breast", "пилешко филе", 200, FoodState.Raw, "grilled", null, new Per100g(120, 22.5m, 0, 2.6m)));
        result.Error!.ToString().Should().Contain("Skipped 1");
    }

    [Fact]
    public void Parser_garbage_becomes_a_friendly_error()
    {
        OpenRouterFoodParser.Read(Response("not json"), "m").Items.Should().BeEmpty();
        OpenRouterFoodParser.Read(new JsonObject(), "m").Error.Should().NotBeNull();
        OpenRouterFoodParser.Read(Response("""{"items":[]}"""), "m").Error!.ToString().Should().Be("No food found in that text.");
    }

    [Fact]
    public void Parser_keeps_sane_fiber_estimates_and_drops_impossible_ones_without_rejecting_the_food()
    {
        var result = OpenRouterFoodParser.Read(Response("""
            {"items":[
              {"nameEn":"oats","nameOriginal":"oats","grams":50,"state":"raw","kcalPer100g":380,"proteinPer100g":13,"carbsPer100g":60,"fatPer100g":7,"fiberPer100g":10,"saturatedFatPer100g":1.2},
              {"nameEn":"chicken","nameOriginal":"chicken","grams":200,"state":"raw","kcalPer100g":120,"proteinPer100g":22.5,"carbsPer100g":0,"fatPer100g":2.6,"fiberPer100g":null,"saturatedFatPer100g":9}
            ]}
            """), "m");

        result.Items.Select(i => (i.Estimated.Fiber, i.Estimated.SaturatedFat)).Should().Equal((10m, 1.2m), ((decimal?)null, (decimal?)null));
    }

    [Fact]
    public void Open_food_facts_converts_kilojoules_when_kcal_is_missing()
    {
        var product = JsonNode.Parse("""
            {"product_name":"Kiselo mlyako","brands":"Vereia, Other","serving_quantity":"400",
             "nutriments":{"energy-kj_100g":418.4,"proteins_100g":3.2,"carbohydrates_100g":4.1,"fat_100g":"3.6"}}
            """)!;

        var info = OpenFoodFactsClient.ReadProduct(product, "96385074")!;

        info.Per100.Should().Be(new Per100g(100, 3.2m, 4.1m, 3.6m));
        info.Brand.Should().Be("Vereia");
        info.ServingGrams.Should().Be(400);
        OpenFoodFactsClient.ReadProduct(JsonNode.Parse("""{"product_name":"x","nutriments":{}}""")!, "1").Should().BeNull();
    }

    [Fact]
    public void Open_food_facts_gives_a_piece_weight_only_for_a_counted_serving_and_a_pack_weight_in_grams()
    {
        var biscuits = OpenFoodFactsClient.ReadProduct(JsonNode.Parse("""
            {"product_name":"Biscuits","serving_quantity":30,"serving_size":"2 biscuits (30 g)","product_quantity":"200","product_quantity_unit":"g",
             "nutriments":{"energy-kcal_100g":480,"proteins_100g":6,"carbohydrates_100g":68,"fat_100g":20}}
            """)!, "1")!;
        biscuits.PieceGrams.Should().Be(15);
        biscuits.PackGrams.Should().Be(200);

        var yogurt = OpenFoodFactsClient.ReadProduct(JsonNode.Parse("""
            {"product_name":"Kiselo mlyako","serving_quantity":"125","serving_size":"125 g","quantity":"400 g",
             "nutriments":{"energy-kcal_100g":62,"proteins_100g":3.3,"carbohydrates_100g":4.2,"fat_100g":3.6}}
            """)!, "2")!;
        yogurt.PieceGrams.Should().BeNull("a serving in grams says nothing about pieces");
        yogurt.PackGrams.Should().Be(400);
    }

    [Theory]
    [InlineData("\"product_name\":\"Fiocchi di latte\",\"product_name_en\":\"Cottage cheese\",\"product_name_bg\":\"Зърнесто прясно сирене\"", "Cottage cheese", "Зърнесто прясно сирене", false)]
    [InlineData("\"product_name\":\"Кисело мляко\"", "Кисело мляко", "Кисело мляко", false)]
    [InlineData("\"product_name\":\"Кренвирши &quot;Стара планина&quot;\"", "Кренвирши \"Стара планина\"", "Кренвирши \"Стара планина\"", false)]
    [InlineData("\"brands\":\"Ben &amp; Jerry&#39;s, Unilever\"", "Ben & Jerry's", null, true)]
    [InlineData("\"product_name\":\"Kiselo mlyako\",\"product_name_en\":\"Yoghurt\"", "Yoghurt", null, false)]
    [InlineData("\"product_name\":\"\",\"product_name_en\":\"Yoghurt\",\"generic_name\":\"Dairy\"", "Yoghurt", null, false)]
    [InlineData("\"product_name\":\" \",\"generic_name\":\"Energy drink\"", "Energy drink", null, false)]
    [InlineData("\"product_name\":\"\",\"brands\":\"Monster, Monster Energy\",\"quantity\":\"500ml\"", "Monster 500ml", null, true)]
    [InlineData("\"brands\":\"Monster\"", "Monster", null, true)]
    [InlineData("\"quantity\":\"500ml\"", "Product 5060337500135", null, true)]
    public void Open_food_facts_products_prefer_english_and_bulgarian_names_and_mark_unnamed(string fields, string name, string? nameBg, bool unnamed)
    {
        var info = OpenFoodFactsClient.ReadProduct(JsonNode.Parse(
            "{" + fields + ""","nutriments":{"energy-kcal_100g":2,"proteins_100g":0,"carbohydrates_100g":0.9,"fat_100g":0}}""")!, "5060337500135")!;

        (info.Name, info.NameBg, info.Unnamed).Should().Be((name, nameBg, unnamed));
    }

    [Fact]
    public void Open_food_facts_fiber_and_saturated_fat_are_read_when_present_and_sane()
    {
        static Per100g Read(string extra) => OpenFoodFactsClient.ReadProduct(JsonNode.Parse(
            $$$"""{"product_name":"Oats","nutriments":{"energy-kcal_100g":370,"proteins_100g":13,"carbohydrates_100g":60,"fat_100g":7{{{extra}}}}}""")!, "1")!.Per100;

        Read(""","fiber_100g":10,"saturated-fat_100g":1.2""").Should().Be(new Per100g(370, 13, 60, 7, 10, 1.2m));
        Read("").Should().Be(new Per100g(370, 13, 60, 7), "a product without them still counts as having nutrition data");
        Read(""","saturated-fat_100g":9,"fiber_100g":-1""").Should().Be(new Per100g(370, 13, 60, 7), "saturated fat above fat and negative fiber are data errors");
    }

    [Fact]
    public async Task Fake_parser_reads_amounts_and_splits_foods()
    {
        var result = await new FakeFoodParser().ParseAsync("200g chicken breast, 150 г cooked rice and a banana", default);

        // "a banana" is a count, not part of the name (Phase 11): one unit, 100 g until the matcher knows the serving.
        result.Items.Select(i => (i.NameEn, i.Grams, i.State, i.Units)).Should().Equal(
            ("chicken breast", 200m, FoodState.NotApplicable, (decimal?)null),
            ("cooked rice", 150m, FoodState.Cooked, (decimal?)null),
            ("banana", 100m, FoodState.NotApplicable, (decimal?)1m));
    }

    [Fact]
    public void Usda_csv_lines_with_quotes_parse()
    {
        UsdaSeed.ParseCsvLine("171077,\"Chicken, broiler, \"\"special\"\", raw\",120.0,22.5,0.0,2.62")
            .Should().Equal("171077", "Chicken, broiler, \"special\", raw", "120.0", "22.5", "0.0", "2.62");
    }
}
