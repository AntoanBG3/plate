using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Core.Time;
using Plate.Web.Features.Food;

namespace Plate.Web.Tests;

/// <summary>"Something's wrong?" on a food another account shared: a private copy, or a report (SPEC 7, 11, 12).</summary>
public class SharedFoodCopyTests(AppFixture host) : IClassFixture<AppFixture>
{
    private readonly PostgresFixture fixture = host.Db;
    private readonly AppFactory app = host.App;

    private static DateOnly Today => UserClock.Today(DateTimeOffset.UtcNow, UserProfile.DefaultTimeZoneId);

    private static Task<FoodItem> ShareAsync(UserScope s, string name = "Айран от село") =>
        s.Foods.CreateManualAsync(name, SharedFoodChangeTests.NewEan(), new Per100g(380.5m, 1.9m, 2.8m, 2, 0.1m, 1.2m), 250, share: true, default, FoodUnit.Millilitres, FoodCategory.Drinks);

    private static async Task<string> PageAsync(HttpClient client, string path) => WebUtility.HtmlDecode(await client.GetStringAsync(path));

    /// <summary>What the form on a page would send: its inputs and the chosen category.</summary>
    private static Dictionary<string, string> FieldsOf(string page)
    {
        var form = Regex.Match(page, "<form method=\"post\"[^>]*action=\"/settings/foods\".*?</form>", RegexOptions.Singleline).Value;
        var fields = Regex.Matches(form, "<input[^>]*>").Select(m => m.Value).Where(i => !i.Contains("type=\"radio\"") || i.Contains("checked"))
            .ToDictionary(i => Regex.Match(i, " name=\"([^\"]*)\"").Groups[1].Value, i => Regex.Match(i, " value=\"([^\"]*)\"").Groups[1].Value);
        fields["category"] = Regex.Match(form, "<option value=\"([^\"]*)\" selected").Groups[1].Value;
        return fields;
    }

    [Fact]
    public async Task A_copy_is_private_wins_the_next_scan_takes_the_usual_words_and_changes_nothing_else()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var (client, userId) = await app.SignedInUserAsync();
        await using var b = new UserScope(fixture, userId);
        await using var c = new UserScope(fixture, await fixture.CreateUserAsync());
        var food = await ShareAsync(s);
        var different = await ShareAsync(s, "Друг айран");
        foreach (var account in new[] { b, c })
        {
            await account.FoodLog.AddAsync([new NewEntry(Today, Meal.Lunch, food.Name, 200, food.Per100(), food.Id, EntrySource.Barcode)], default);
            await account.Repeat.RememberAsync([("айран", food.Id), ("друг айран", different.Id)], default);
        }

        var entryId = (await b.Db.FoodLog.SingleAsync()).Id;
        var scan = $"/food/barcode?date={Today:yyyy-MM-dd}&meal=Lunch&code={food.Barcode}";
        foreach (var path in new[] { scan, $"/food/entries/{entryId}" })
        {
            (await PageAsync(client, path)).Should().Contain("Added by another user").And.Contain("Something's wrong?")
                .And.Contain($"href=\"/settings/foods/new?from={food.Id}\"").And.Contain($"href=\"/feedback/new?about=Barcode&id={food.Id}\"")
                .And.NotContain("Wrong product or values?");
        }

        var fields = FieldsOf(await PageAsync(client, $"/settings/foods/new?from={food.Id}"));
        fields.Should().Contain("from", food.Id.ToString()).And.Contain("barcode", food.Barcode!).And.Contain("kcal", "380.5");
        fields["kcal"] = "38.5";
        var token = fields["__RequestVerificationToken"];
        AppFactory.IsRedirectTo(await AppFactory.PostAsync(client, "/settings/foods", token, fields), "/settings/foods").Should().BeTrue();

        await using var now = new UserScope(fixture, userId);
        var copy = (await now.Foods.FindByBarcodeAsync(food.Barcode!, default))!;
        copy.Id.Should().NotBe(food.Id);
        (copy.OwnerUserId, copy.Source).Should().Be((userId, FoodSource.Manual));
        OwnFoodInput.From(copy).Should().Be(OwnFoodInput.From(food) with { Kcal = 38.5m });
        (await PageAsync(client, scan)).Should().NotContain("Added by another user").And.NotContain("Something's wrong?").And.Contain("Wrong product or values?");

        (await now.Db.UsualFoods.OrderBy(u => u.Phrase).Select(u => u.FoodItemId).ToListAsync()).Should().BeEquivalentTo([copy.Id, different.Id]);
        var entry = await now.Db.FoodLog.SingleAsync();
        (entry.FoodItemId, entry.Kcal).Should().Be((food.Id, 761m));
        (await now.FoodLog.RecentsAsync(Today, Meal.Lunch, default)).Should().ContainSingle().Which.FoodItemId.Should().Be(food.Id);

        await using var others = new UserScope(fixture, c.UserId);
        var shared = (await others.Foods.FindByBarcodeAsync(food.Barcode!, default))!;
        (shared.Id, shared.KcalPer100g, shared.OwnerUserId).Should().Be((food.Id, 380.5m, null));
        (await others.Db.UsualFoods.Select(u => u.FoodItemId).ToListAsync()).Should().BeEquivalentTo([food.Id, different.Id]);

        // Asked again, the copy opens, and a form still open from before is refused.
        AppFactory.IsRedirectTo(await client.GetAsync($"/settings/foods/new?from={food.Id}"), $"/settings/foods/{copy.Id}").Should().BeTrue();
        (await AppFactory.PostAsync(client, "/settings/foods", token, fields)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Someone_elses_private_food_cannot_be_copied_and_its_words_stay()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var (client, userId) = await app.SignedInUserAsync();
        await using var b = new UserScope(fixture, userId);
        var theirs = await s.Foods.CreateManualAsync("Тайна рецепта", SharedFoodChangeTests.NewEan(), new Per100g(50, 1, 10, 0), null, share: false, default);
        (await client.GetAsync($"/settings/foods/new?from={theirs.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.GetAsync($"/settings/foods/new?from={int.MaxValue}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Only the words for a shared food move, whatever id is sent.
        var mine = await b.OwnFoods.AddAsync(OwnFoodInput.From(theirs) with { Name = "Моя", Barcode = null }, default);
        await b.Repeat.RememberAsync([("моя", mine.Id)], default);
        await b.OwnFoods.AddAsync(OwnFoodInput.From(theirs) with { Name = "Друга", Barcode = null }, default, copyOf: mine.Id);
        (await b.Db.UsualFoods.AsNoTracking().SingleAsync()).FoodItemId.Should().Be(mine.Id);
    }

    [Fact]
    public async Task A_report_carries_the_food_and_its_admin_page_links_to_it_while_it_is_shared()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var (client, _) = await app.SignedInUserAsync();
        var food = await ShareAsync(s);
        (await PageAsync(client, $"/feedback/new?about=Barcode&id={food.Id}")).Should().Contain("About: Айран от село");
        var token = await AppFactory.TokenAsync(client, "/feedback/new");
        var fields = FeedbackTests.Report("380 kcal should be 38");
        (fields["source"], fields["aboutId"]) = ("Barcode", food.Id.ToString());
        var id = await FeedbackTests.IdOf(await FeedbackTests.QueuePost(client, "/feedback", token, fields));

        await using var db = fixture.CreateContext(null);
        var about = JsonNode.Parse((await db.Feedback.IgnoreQueryFilters().SingleAsync(f => f.Id == id)).Context)!["about"]!;
        (about["id"]!.GetValue<int>(), about["barcode"]!.GetValue<string>(), about["kcalPer100g"]!.GetValue<decimal>()).Should().Be((food.Id, food.Barcode!, 380.5m));

        var dev = await AdminTests.UnlockedDevAsync(app);
        var link = $"href=\"/admin/foods/{food.Id}?from=feedback%2F{id}\"";
        (await dev.GetStringAsync($"/admin/feedback/{id}")).Should().Contain(link);
        (await dev.GetAsync($"/admin/foods/{food.Id}")).StatusCode.Should().Be(HttpStatusCode.OK);

        await s.OwnFoods.StopSharingAsync(food.Id, default);
        (await dev.GetStringAsync($"/admin/feedback/{id}")).Should().Contain("380 kcal should be 38").And.NotContain(link);
    }

    /// <summary>The admin page reads these names back from stored reports, so they can't change.</summary>
    [Theory]
    [InlineData("""{"page":"/food/barcode","about":{"kind":"foodItem","id":FOOD,"name":"Айран","barcode":"3800123456787","source":"Manual","shared":true,"kcalPer100g":380.5}}""", true)]
    [InlineData("""{"page":"/food/entries/7","about":{"kind":"foodEntry","id":FOOD,"description":"Айран"}}""", false)]
    [InlineData("""{"page":"/today"}""", false)]
    public async Task A_stored_report_is_read_by_its_fixed_names(string context, bool linked)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var food = await ShareAsync(s);
        await using var db = fixture.CreateContext(null);
        var report = new Core.Domain.Feedback
        {
            ClientId = Guid.NewGuid(), UserId = s.UserId, CreatedAt = DateTimeOffset.UtcNow, Source = FeedbackSource.Barcode, Message = "Wrong",
            Context = context.Replace("FOOD", food.Id.ToString()),
        };
        db.Feedback.Add(report);
        await db.SaveChangesAsync();
        var dev = await AdminTests.UnlockedDevAsync(app);
        (await dev.GetStringAsync($"/admin/feedback/{report.Id}")).Contains($"/admin/foods/{food.Id}?from=").Should().Be(linked);
    }
}
