using System.Net;
using System.Text.Json.Nodes;
using FluentAssertions;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Web.Data;
using Plate.Web.Data.Seed;
using Plate.Web.Features.Export;
using Plate.Web.Features.Food;
using Plate.Web.Integrations;
using Plate.Web.Cli;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Plate.Web.Tests;

/// <summary>Where a food's category comes from: the seed files, Open Food Facts, the food form and recipes (SPEC 6.8).</summary>
public class FoodCategoryTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string AddPage = "/food/add?date=2026-10-05&meal=Lunch&tab=manual";

    private static string TempCsv(params string[] lines)
    {
        var path = Path.Combine(Path.GetTempPath(), $"gym-seed-{Guid.NewGuid():N}.csv");
        File.WriteAllLines(path, lines);
        return path;
    }

    private static string NewBarcode() => "38" + Random.Shared.NextInt64(10_000_000_000, 99_999_999_999);

    [Fact]
    public async Task The_shipped_foods_have_categories_and_a_database_seeded_before_them_gets_them()
    {
        await using var db = fixture.CreateContext(null);
        var foods = db.FoodItems.IgnoreQueryFilters().Where(f => f.OwnerUserId == null);
        async Task CheckAsync()
        {
            (await foods.Where(f => f.Name == "Bananas, raw").Select(f => f.Category).SingleAsync()).Should().Be(FoodCategory.Fruit);
            (await foods.Where(f => f.Barcode == "3800102751490").Select(f => f.Category).SingleAsync()).Should().Be(FoodCategory.SweetsAndSnacks);
            (await foods.Where(f => f.NameBg == "Бял хляб, Пекарна Лидл").Select(f => f.Category).SingleAsync()).Should().Be(FoodCategory.BreadAndGrains);
        }

        await CheckAsync();
        await foods.ExecuteUpdateAsync(u => u.SetProperty(f => f.Category, (FoodCategory?)null));

        await UsdaSeed.SeedAsync(db, UsdaSeed.DefaultPath, default);
        await BgFoodSeed.SeedAsync(db, BgFoodSeed.DefaultPath, default);

        await CheckAsync();
    }

    [Fact]
    public async Task Search_can_be_narrowed_to_a_category_and_the_category_can_be_looked_through_without_a_search()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        await using var other = new UserScope(fixture, await fixture.CreateUserAsync());
        FoodItem Own(string userId, string name) => new() { Name = name, OwnerUserId = userId, Source = FoodSource.Manual, Category = FoodCategory.Fruit, KcalPer100g = 50 };
        s.Db.FoodItems.Add(Own(s.UserId, "My very long banana dessert name"));
        s.Db.FoodItems.Add(new() { Name = "Kaki", Brand = "A shop", Source = FoodSource.OpenFoodFacts, Category = FoodCategory.Fruit, KcalPer100g = 70 });
        await s.Db.SaveChangesAsync();
        other.Db.FoodItems.Add(Own(other.UserId, "Fig"));
        await other.Db.SaveChangesAsync();
        async Task<List<FoodItem>> FoundAsync(string query, FoodCategory? category)
        {
            var ids = (await s.Foods.SearchForPickerAsync(query, 20, default, category: category)).Select(f => f.Id).ToList();
            var foods = await s.Db.FoodItems.Where(f => ids.Contains(f.Id)).ToListAsync();
            return ids.Select(id => foods.Single(f => f.Id == id)).ToList();
        }

        (await FoundAsync("banana", null)).Select(f => f.Category).Distinct().Should().HaveCountGreaterThan(1, "without a category all of them are searched");
        var fruit = await FoundAsync("banana", FoodCategory.Fruit);
        fruit.Should().NotBeEmpty().And.OnlyContain(f => f.Category == FoodCategory.Fruit).And.Contain(f => f.Name == "Bananas, raw");

        var all = await FoundAsync("", FoodCategory.Fruit);
        all.Should().HaveCount(20).And.OnlyContain(f => f.Category == FoodCategory.Fruit && f.OwnerUserId != other.UserId);
        all[0].OwnerUserId.Should().Be(s.UserId, "own foods come first");
        all.Should().OnlyContain(f => f.Brand == null, "the plain foods come before those of a brand, however short their names are");
        (await FoundAsync("", null)).Should().BeEmpty();

        s.Db.FoodItems.Add(new() { Name = "My soup", OwnerUserId = s.UserId, Source = FoodSource.Recipe, Category = FoodCategory.Dishes, KcalPer100g = 60 });
        await s.Db.SaveChangesAsync();
        (await s.Foods.SearchForPickerAsync("", 20, default, category: FoodCategory.Dishes)).Should().Contain(f => f.Name == "My soup");
        (await s.Foods.SearchForPickerAsync("", 20, default, excludeRecipes: true, category: FoodCategory.Dishes)).Should().NotContain(f => f.Name == "My soup");
    }

    [Fact]
    public async Task The_search_tab_keeps_the_chosen_category()
    {
        await using var app = new AppFactory(fixture);
        var (client, _) = await app.SignedInClientAsync();
        var html = WebUtility.HtmlDecode(await client.GetStringAsync("/food/add?meal=Lunch&tab=search&q=&category=Fruit"));
        html.Should().Contain("<option value=\"Fruit\" selected=\"selected\">").And.Contain("class=\"portion\"");
        html.Should().NotContain("off=true", "Open Food Facts needs something to search for");
        WebUtility.HtmlDecode(await client.GetStringAsync("/food/add?meal=Lunch&tab=search&q=banana&category=Fruit")).Should().Contain("q=banana&category=Fruit&off=true");
        WebUtility.HtmlDecode(await client.GetStringAsync("/food/barcode?meal=Lunch&code=4006381333931&from=search&q=banana&category=Fruit"))
            .Should().Contain("tab=search&q=banana&category=Fruit&off=true", "back from a product to the same search");
        (await client.GetStringAsync("/food/add?meal=Lunch&tab=search")).Should().NotContain("class=\"portion\"").And.NotContain("Nothing saved matches");
    }

    [Fact]
    public async Task A_category_that_is_already_there_and_a_private_food_are_left_alone()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var (chosen, shared) = (NewBarcode(), NewBarcode());
        var userId = await fixture.CreateUserAsync();
        await using (var db = fixture.CreateContext(userId))
        {
            db.FoodItems.AddRange(
                new FoodItem { Name = $"Chosen {tag}", Barcode = chosen, Source = FoodSource.Manual, Category = FoodCategory.Drinks },
                new FoodItem { Name = $"Private {tag}", Barcode = shared, OwnerUserId = userId, Source = FoodSource.Manual });
            await db.SaveChangesAsync();
        }

        var csv = TempCsv(
            "kind,barcode,name_bg,name_en,brand,kcal,protein,carbs,fat,serving_g,source,fiber,satfat,piece_g,basis,category",
            $"product,{chosen},Айрян {tag},,,38,1.8,2.6,2.2,,https://example.test,,,,,DairyAndEggs",
            $"product,{shared},Сирене {tag},,,260,17,1,21,,https://example.test,,,,,DairyAndEggs",
            $"generic,,Нещо {tag},Something {tag},,100,1,1,1,,https://example.test,,,,,");
        await using (var db = fixture.CreateContext(null))
        {
            await BgFoodSeed.SeedAsync(db, csv, default);
        }

        await using var check = fixture.CreateContext(null);
        var foods = check.FoodItems.IgnoreQueryFilters();
        (await foods.SingleAsync(f => f.Barcode == chosen)).Category.Should().Be(FoodCategory.Drinks);
        (await foods.SingleAsync(f => f.Barcode == shared && f.OwnerUserId == userId)).Category.Should().BeNull();
        (await foods.SingleAsync(f => f.Barcode == shared && f.OwnerUserId == null)).Category.Should().Be(FoodCategory.DairyAndEggs);
        (await foods.SingleAsync(f => f.Name == $"Something {tag}")).Category.Should().BeNull();
    }

    /// <summary>New rows get their category by hand, so an import that forgets the column fails here.</summary>
    [Theory]
    [InlineData("usda-foods.csv", 9, 0.93)] // baby foods and the foods of indigenous peoples have none
    [InlineData("bg-foods.csv", 15, 0.99)]
    public void Almost_every_shipped_food_has_a_category(string file, int column, double share)
    {
        var categories = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Data", "Seed", file)).Skip(1)
            .Select(line => UsdaSeed.Category(UsdaSeed.ParseCsvLine(line), column)).ToList();

        categories.Count(c => c is not null).Should().BeGreaterThan((int)(categories.Count * share));
        categories.OfType<FoodCategory>().Distinct().Should().BeEquivalentTo(Enum.GetValues<FoodCategory>());
    }

    [Fact]
    public async Task A_scanned_product_gets_its_category_from_Open_Food_Facts()
    {
        const string barcode = "5901234123457";
        ProductInfo Read(string tags) => OpenFoodFactsClient.ReadProduct(JsonNode.Parse(
            $"{{\"product_name\":\"x\",{tags}\"nutriments\":{{\"energy-kcal_100g\":60,\"proteins_100g\":3,\"carbohydrates_100g\":5,\"fat_100g\":3}}}}")!, barcode)!;
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        void Answer(string tags) => s.FoodDatabase.Products[barcode] = new ProductLookup(LookupStatus.Found, Read(tags));

        Answer("\"categories_tags\":[\"en:dairies\",\"en:kefir\"],");
        var kefir = (await s.Foods.LookupBarcodeAsync(barcode, default)).Item!;
        kefir.Category.Should().Be(FoodCategory.DairyAndEggs);

        // Read again later: the category it has stays, since those of the shipped foods were checked by hand.
        Answer("\"categories_tags\":[\"en:beverages\"],");
        (await s.Foods.RefreshOpenFoodFactsAsync(barcode, default)).Item!.Category.Should().Be(FoodCategory.DairyAndEggs);
        kefir.Category = null;
        (await s.Foods.RefreshOpenFoodFactsAsync(barcode, default)).Item!.Category.Should().Be(FoodCategory.Drinks);

        Read("").Category.Should().BeNull("the product has no tags");
        Read("\"categories_tags\":null,").Category.Should().BeNull();
    }

    [Fact]
    public async Task The_food_form_saves_the_chosen_category_and_it_is_exported()
    {
        await using var app = new AppFactory(fixture);
        var (client, email) = await app.SignedInClientAsync();
        var token = await AppFactory.TokenAsync(client, AddPage);
        Task<HttpResponseMessage> SaveAsync(string name, string? category, string grams = "150") =>
            client.PostAsync("/food/items", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["date"] = "2026-10-05", ["meal"] = "Lunch", ["name"] = name, ["kcal"] = "45", ["protein"] = "0.7", ["carbs"] = "10", ["fat"] = "0.2",
                ["grams"] = grams, ["category"] = category ?? "", ["requestId"] = Guid.NewGuid().ToString(), ["__RequestVerificationToken"] = token,
            }));

        (await SaveAsync("Juice of the day", "Drinks")).StatusCode.Should().Be(HttpStatusCode.Redirect);
        (await SaveAsync("Mystery", null)).StatusCode.Should().Be(HttpStatusCode.Redirect);
        await SaveAsync("Forged", "99"); // refused, so it isn't among the foods below
        var refused = WebUtility.HtmlDecode(await (await SaveAsync("Too much", "Fruit", grams: "3001")).Content.ReadAsStringAsync());

        refused.Should().MatchRegex("<option value=\"Fruit\" selected=\"selected\">", "the choice is kept with an error");
        await using var find = fixture.CreateContext(null);
        var userId = await find.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync();
        await using var db = fixture.CreateContext(userId);
        (await db.FoodItems.Where(f => f.OwnerUserId == userId).OrderBy(f => f.Id).Select(f => new { f.Name, f.Category }).ToListAsync())
            .Should().BeEquivalentTo([new { Name = "Juice of the day", Category = (FoodCategory?)FoodCategory.Drinks }, new { Name = "Mystery", Category = (FoodCategory?)null }]);
        var files = ExportTests.Unzip(await new DataExport(db).ZipAsync(default));
        files["private_foods.csv"].Should().Contain(",Manual,g,Drinks\r\n").And.Contain(",Manual,g,\r\n");
    }

    [Fact]
    public async Task A_new_recipe_is_a_dish()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var recipes = new RecipeService(s.Db, new FixedCurrentUser(s.UserId), TimeProvider.System, new FakeFoodParser(), s.Matcher, s.Foods);

        var recipe = await recipes.SaveAsync(null, "Мусака", null, [new("Картофи", 500, null, new Per100g(77, 2, 17, 0.1m))], default);

        recipe.Category.Should().Be(FoodCategory.Dishes);

        // One from before there were categories gets it when it is saved again.
        recipe.Category = null;
        await s.Db.SaveChangesAsync();
        (await recipes.SaveAsync(recipe.Id, "Мусака", null, [new("Картофи", 400, null, new Per100g(77, 2, 17, 0.1m))], default)).Category.Should().Be(FoodCategory.Dishes);
    }

    private static ProductInfo Product(string barcode, string name, FoodCategory? category) => new(barcode, name, null, new Per100g(60, 3, 5, 3), null, Category: category);

    [Fact]
    public async Task A_product_already_stored_without_a_category_takes_the_one_it_is_found_with()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        const string barcode = "4000417025005";
        s.FoodDatabase.Products[barcode] = new(LookupStatus.Found, Product(barcode, "Chocolate", null));
        (await s.Foods.LookupBarcodeAsync(barcode, default)).Item!.Category.Should().BeNull();

        (await s.Foods.CacheAsync(Product(barcode, "Other name", FoodCategory.SweetsAndSnacks), default))
            .Should().Match<FoodItem>(f => f.Category == FoodCategory.SweetsAndSnacks && f.Name == "Chocolate");
        (await s.Foods.CacheAsync(Product(barcode, "Chocolate", FoodCategory.Drinks), default)).Category.Should().Be(FoodCategory.SweetsAndSnacks, "the one it has stays");
    }

    [Fact]
    public async Task The_categories_of_products_from_before_them_are_filled_in_from_the_command_line()
    {
        var off = new FakeFoodDatabase();
        await using var app = new AppFactory(fixture, services: s => s.AddSingleton<IFoodDatabase>(off));
        var (known, unknown, typed) = ("4006381333931", "4000417025005", "5449000000996");
        await using (var db = fixture.CreateContext(null))
        {
            // The products other tests left without a category would each cost a pause here.
            await db.FoodItems.IgnoreQueryFilters().Where(f => f.Source == FoodSource.OpenFoodFacts && f.Category == null).ExecuteUpdateAsync(u => u.SetProperty(f => f.Category, FoodCategory.Drinks));
            await db.FoodItems.IgnoreQueryFilters().Where(f => f.Barcode == known || f.Barcode == unknown || f.Barcode == typed).ExecuteDeleteAsync();
            db.FoodItems.AddRange(
                new FoodItem { Name = "Known", Barcode = known, Source = FoodSource.OpenFoodFacts, KcalPer100g = 90 },
                new FoodItem { Name = "Unknown", Barcode = unknown, Source = FoodSource.OpenFoodFacts },
                new FoodItem { Name = "Typed", Barcode = typed, Source = FoodSource.Manual });
            await db.SaveChangesAsync();
        }

        off.Products[known] = new(LookupStatus.Found, Product(known, "Renamed", FoodCategory.Fruit));
        off.Products[typed] = new(LookupStatus.Found, Product(typed, "Typed", FoodCategory.Fruit));
        var output = new StringWriter();
        (await AdminCommand.RunAsync(app.Services, ["admin", "fill-categories"], output)).Should().Be(0);

        output.ToString().Trim().Should().Be("2 products without a category: asked about 2, filled in 1.");
        await using var check = fixture.CreateContext(null);
        var foods = check.FoodItems.IgnoreQueryFilters().Where(f => f.OwnerUserId == null);
        (await foods.SingleAsync(f => f.Barcode == known)).Should().Match<FoodItem>(f => f.Category == FoodCategory.Fruit && f.Name == "Known" && f.KcalPer100g == 90);
        (await foods.SingleAsync(f => f.Barcode == typed)).Category.Should().BeNull();
        (await check.AdminAudit.CountAsync(a => a.Action == Plate.Web.Features.Admin.AuditActions.CategoryFill)).Should().Be(1);

        off.Products[unknown] = ProductLookup.Of(LookupStatus.RateLimited);
        (await AdminCommand.RunAsync(app.Services, ["admin", "fill-categories"], new StringWriter())).Should().Be(1, "the rest has to wait");
    }

    [Fact]
    public async Task Products_of_other_categories_are_not_shown_under_the_chosen_one()
    {
        var off = new FakeFoodDatabase { Found = { Product("4006381333931", "Banana split", FoodCategory.SweetsAndSnacks), Product("4000417025005", "Banana chips", null) } };
        await using var app = new AppFactory(fixture, services: s => s.AddSingleton<IFoodDatabase>(off));
        var (client, _) = await app.SignedInClientAsync();
        Task<string> SearchAsync(string category) => client.GetStringAsync($"/food/add?meal=Lunch&tab=search&q=banana&off=true&category={category}");

        (await SearchAsync("")).Should().Contain("Banana split").And.Contain("Banana chips");
        (await SearchAsync("SweetsAndSnacks")).Should().Contain("Banana split").And.NotContain("Banana chips");
        (await SearchAsync("Drinks")).Should().Contain("No products in this category.").And.NotContain("Banana split");
    }
}
