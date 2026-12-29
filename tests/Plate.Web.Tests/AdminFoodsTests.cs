using System.Net;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Web.Data;
using Plate.Web.Data.Seed;
using Plate.Web.Features.Admin;
using Plate.Web.Features.Food;

namespace Plate.Web.Tests;

/// <summary>Correcting and removing shared foods in the admin area (SPEC 12, Foods).</summary>
public class AdminFoodsTests(AppFixture host) : IClassFixture<AppFixture>
{
    private readonly PostgresFixture fixture = host.Db;
    private readonly AppFactory app = host.App;

    private static string Tag(string name) => $"Zq{Guid.NewGuid().ToString("N")[..8]} {name}";

    private async Task<FoodItem> AddAsync(string name, FoodSource source = FoodSource.Manual, string? barcode = null, string? addedBy = null, bool unnamed = false)
    {
        await using var db = fixture.CreateContext(null);
        var food = new FoodItem
        {
            Name = name, Source = source, Barcode = barcode ?? SharedFoodChangeTests.NewEan(), AddedByUserId = addedBy, Unnamed = unnamed,
            KcalPer100g = 100, ProteinPer100g = 20, CarbsPer100g = 0, FatPer100g = 2, DefaultServingGrams = 150, Category = FoodCategory.Meat,
        };
        db.FoodItems.Add(food);
        await db.SaveChangesAsync();
        return food;
    }

    private static Dictionary<string, string> Form(string name, string kcal = "100", string nameBg = "", string brand = "") => new()
    {
        ["name"] = name, ["nameBg"] = nameBg, ["brand"] = brand, ["category"] = "Meat", ["unit"] = "Grams",
        ["kcal"] = kcal, ["protein"] = "20", ["carbs"] = "0", ["fat"] = "2", ["saturatedFat"] = "", ["fiber"] = "", ["servingGrams"] = "150",
    };

    private static async Task<string> PageAsync(HttpClient client, string path) => WebUtility.HtmlDecode(await client.GetStringAsync(path));

    /// <summary>An account with two entries of the food: one that shows its name's label and one with a label of its own.</summary>
    private async Task<UserScope> LoggedByAsync(FoodItem food)
    {
        var s = new UserScope(fixture, await fixture.CreateUserAsync());
        await s.FoodLog.AddAsync([.. new[] { null, "grilled" }.Select(status =>
            new NewEntry(new DateOnly(2026, 10, 5), Meal.Lunch, food.Name, 200, food.Per100(), food.Id, EntrySource.Search, Status: status))], default);
        return s;
    }

    private async Task<List<(string Description, decimal Kcal, string? Status, int? FoodItemId)>> EntriesAsync(UserScope s)
    {
        await using var db = fixture.CreateContext(s.UserId);
        return (await db.FoodLog.OrderBy(e => e.Id).ToListAsync()).Select(e => (e.Description, e.Kcal, e.Status, e.FoodItemId)).ToList();
    }

    [Fact]
    public async Task Without_the_role_every_route_is_a_404_and_without_the_unlock_it_asks_for_it()
    {
        var food = await AddAsync(Tag("чужда"));
        var (client, _) = await app.SignedInClientAsync();
        var token = await AppFactory.TokenAsync(client, "/settings");
        var (dev, _, _) = await AdminTests.DevAsync(app);
        var devToken = await AppFactory.TokenAsync(dev, "/settings");
        foreach (var path in new[] { "/admin/foods", $"/admin/foods?q={food.Barcode}", $"/admin/foods/{food.Id}" })
        {
            (await client.GetAsync(path)).StatusCode.Should().Be(HttpStatusCode.NotFound);
            AppFactory.IsRedirectTo(await dev.GetAsync(path), "/admin/unlock").Should().BeTrue();
        }

        foreach (var path in new[] { $"/admin/foods/{food.Id}", $"/admin/foods/{food.Id}/remove" })
        {
            (await AppFactory.PostAsync(client, path, token, Form("Друго"))).StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await AppFactory.PostAsync(dev, path, devToken, Form("Друго"))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }

        await using var db = fixture.CreateContext(null);
        (await db.FoodItems.SingleAsync(f => f.Id == food.Id)).Name.Should().Be(food.Name);
    }

    [Fact]
    public async Task Foods_are_found_by_name_or_barcode_and_only_the_latest_typed_in_are_listed_before_that()
    {
        var (manual, product) = (await AddAsync(Tag("айран")), await AddAsync(Tag("100% боза"), FoodSource.OpenFoodFacts));
        var usda = await AddAsync(Tag("oats"), FoodSource.Usda);
        var reference = await AddAsync(Tag("мусака"), FoodSource.Reference);
        await using var owner = new UserScope(fixture, await fixture.CreateUserAsync());
        var mine = await owner.OwnFoods.AddAsync(new(Tag("частна"), SharedFoodChangeTests.NewEan(), null, FoodUnit.Grams, 50, 1, 1, 1, null, null, null), default);
        await using var db = fixture.CreateContext(null);
        var seeded = await db.FoodItems.Where(f => f.Source == FoodSource.OpenFoodFacts && f.OwnerUserId == null && f.Barcode != null).OrderBy(f => f.Id).FirstAsync();
        var retired = await AddAsync(Tag("мюсли"), FoodSource.OpenFoodFacts, barcode: DataFixups.RetiredBarcodes().First());
        var admin = await AdminTests.UnlockedDevAsync(app);
        async Task<bool> ListsAsync(FoodItem food, string? q) =>
            (await PageAsync(admin, "/admin/foods" + (q is null ? "" : $"?q={Uri.EscapeDataString(q)}"))).Contains($"href=\"/admin/foods/{food.Id}\"");

        (await ListsAsync(manual, null)).Should().BeTrue();
        (await ListsAsync(product, null)).Should().BeFalse();
        foreach (var food in new[] { manual, product })
        {
            (await ListsAsync(food, food.Name.ToUpperInvariant())).Should().BeTrue();
            (await ListsAsync(food, food.Barcode!.Insert(7, " "))).Should().BeTrue();
        }

        (await ListsAsync(manual, "%")).Should().BeFalse("a percent sign is searched for as it is");
        foreach (var food in new[] { usda, reference, mine, seeded, retired })
        {
            (await ListsAsync(food, food.Barcode)).Should().BeFalse();
            (await admin.GetAsync($"/admin/foods/{food.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
            foreach (var action in new[] { "", "/remove" })
            {
                (await AppFactory.PostAsync(admin, $"/admin/foods/{food.Id}{action}", await AppFactory.TokenAsync(admin, $"/admin/foods/{manual.Id}"), Form("Друго")))
                    .StatusCode.Should().Be(HttpStatusCode.NotFound);
            }
        }
    }

    [Theory]
    [InlineData(FoodSource.Manual)]
    [InlineData(FoodSource.OpenFoodFacts)]
    public async Task A_correction_reaches_later_logs_only_and_is_audited_with_what_it_was(FoodSource source)
    {
        var food = await AddAsync(Tag("пиле raw"), source, addedBy: source == FoodSource.Manual ? "someone" : null, unnamed: source == FoodSource.OpenFoodFacts);
        await using var a = await LoggedByAsync(food);
        await using var b = await LoggedByAsync(food);
        var admin = await AdminTests.UnlockedDevAsync(app);
        var path = $"/admin/foods/{food.Id}";
        var page = await PageAsync(admin, path);
        page.Should().Contain("in the log of 2 accounts, 4 entries").And.Contain(food.Barcode).And.NotContain("name=\"barcode\"").And.NotContain("test.local");
        page.Contains("admin refresh-barcode").Should().Be(source == FoodSource.OpenFoodFacts);
        var token = await AppFactory.TokenAsync(admin, path);

        AppFactory.IsRedirectTo(await AppFactory.PostAsync(admin, path, token, Form(food.Name)), "/admin/foods").Should().BeTrue();
        var renamed = Tag("пиле cooked");
        var form = Form(renamed, "165,5", "Пиле", "Градус");
        form["barcode"] = SharedFoodChangeTests.NewEan();
        AppFactory.IsRedirectTo(await AppFactory.PostAsync(admin, path, token, form), "/admin/foods").Should().BeTrue();

        await using var db = fixture.CreateContext(null);
        var saved = await db.FoodItems.SingleAsync(f => f.Id == food.Id);
        (saved.Name, saved.NameBg, saved.Brand, saved.KcalPer100g, saved.Barcode, saved.Unnamed).Should().Be((renamed, "Пиле", "Градус", 165.5m, food.Barcode, false));
        foreach (var account in new[] { a, b })
        {
            (await EntriesAsync(account)).Should().Equal((food.Name, 200m, "raw", food.Id), (food.Name, 200m, "grilled", food.Id));
            await using var later = new UserScope(fixture, account.UserId);
            var recent = (await later.FoodLog.RecentsAsync(new DateOnly(2026, 10, 5), Meal.Lunch, default)).Should().ContainSingle().Subject;
            recent.Per100.Kcal.Should().Be(165.5m);
            recent.Description.Should().EndWith("(Градус)").And.NotBe(food.Name);
        }

        var row = await db.AdminAudit.SingleAsync(x => x.Target == $"#{food.Id} {food.Barcode}");
        (row.Action, row.Via, row.Detail).Should().Be(("shared-food-change", AdminVia.Web, $"was kcal 100, name \"{food.Name}\", Bulgarian name none, brand none"));
        (await PageAsync(admin, $"/admin/foods?q={food.Barcode}")).Should().Contain($"changed {row.At.ToUniversalTime().ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture)}");
    }

    [Fact]
    public async Task Removing_a_food_keeps_what_was_logged_with_its_label_and_audits_all_its_values()
    {
        var food = await AddAsync(Tag("пиле raw"));
        await using var a = await LoggedByAsync(food);
        await using var b = await LoggedByAsync(food);
        await a.FoodLog.DeleteAsync((await a.Db.FoodLog.OrderBy(e => e.Id).FirstAsync()).Id, default);
        a.Db.UsualFoods.Add(new UsualFood { UserId = a.UserId, Phrase = "пиле", FoodItemId = food.Id, LastUsedAt = DateTimeOffset.UtcNow });
        await a.Db.SaveChangesAsync();
        var admin = await AdminTests.UnlockedDevAsync(app);
        var token = await AppFactory.TokenAsync(admin, $"/admin/foods/{food.Id}");

        AppFactory.IsRedirectTo(await AppFactory.PostAsync(admin, $"/admin/foods/{food.Id}/remove", token), "/admin/foods").Should().BeTrue();

        await using var db = fixture.CreateContext(null);
        (await db.FoodItems.AnyAsync(f => f.Id == food.Id)).Should().BeFalse();
        (await db.UsualFoods.IgnoreQueryFilters().AnyAsync(u => u.UserId == a.UserId)).Should().BeFalse();
        (await EntriesAsync(b)).Should().Equal((food.Name, 200m, "raw", null), (food.Name, 200m, "grilled", null));
        (await db.FoodLog.IgnoreQueryFilters().SingleAsync(e => e.UserId == a.UserId && e.DeletedAt != null)).Status.Should().Be("raw");
        var row = await db.AdminAudit.SingleAsync(x => x.Target == $"#{food.Id} {food.Barcode}");
        (row.Action, row.Detail).Should().Be(("shared-food-remove", $"was kcal 100, protein 20, carbs 0, fat 2, serving 150, unit Grams, category Meat, name \"{food.Name}\""));
    }

    /// <summary>The seeds and fixups run on every start (SPEC 10); a food that can be corrected here must come through one as it was saved.</summary>
    [Fact]
    public async Task A_start_leaves_corrected_foods_as_they_are()
    {
        // One was typed in by hand before the files had the product: its barcode is in them, with a category and fiber.
        string taken;
        await using (var db = fixture.CreateContext(null))
        {
            var product = await db.FoodItems.Where(f => f.OwnerUserId == null && f.Source == FoodSource.OpenFoodFacts && f.Category != null && f.FiberPer100g != null).OrderBy(f => f.Id).FirstAsync();
            taken = product.Barcode!;
            db.FoodItems.Remove(product);
            await db.SaveChangesAsync();
        }

        var foods = new[] { await AddAsync(Tag("боза")), await AddAsync(Tag("вафла"), FoodSource.OpenFoodFacts), await AddAsync(Tag("бисквити"), barcode: taken) };
        var dev = await AdminTests.UnlockedDevAsync(app);
        foreach (var food in foods)
        {
            var form = Form("Вафла", "480", "Вафла");
            form["category"] = form["servingGrams"] = "";
            AppFactory.IsRedirectTo(await AppFactory.PostAsync(dev, $"/admin/foods/{food.Id}", await AppFactory.TokenAsync(dev, $"/admin/foods/{food.Id}"), form), "/admin/foods").Should().BeTrue();
        }

        var ids = foods.Select(f => f.Id).ToList();
        async Task<List<string>> StoredAsync()
        {
            await using var db = fixture.CreateContext(null);
            return (await db.FoodItems.Where(f => ids.Contains(f.Id)).OrderBy(f => f.Id).ToListAsync()).Select(f => System.Text.Json.JsonSerializer.Serialize(f)).ToList();
        }

        var before = await StoredAsync();
        await using (var db = fixture.CreateContext(null))
        {
            await StartupData.PrepareAsync(db, new ConfigurationBuilder().Build(), AppContext.BaseDirectory, NullLogger.Instance, default);
        }

        (await StoredAsync()).Should().Equal(before).And.OnlyContain(f => f.Contains("480"));
    }
}
