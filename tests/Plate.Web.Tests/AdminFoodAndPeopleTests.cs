using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Web.Features.Admin;
using Plate.Web.Features.Feedback;
using Plate.Web.ViewModels;
using Plate.Web.Features.Food;

namespace Plate.Web.Tests;

/// <summary>The admin area's Food and People: a parse and a label with both sides, and the accounts in one list (SPEC 12).</summary>
public class AdminFoodAndPeopleTests(AppFixture shared) : IClassFixture<AppFixture>
{
    private readonly AppFactory app = shared.App;
    private readonly PostgresFixture fixture = shared.Db;

    private static async Task<string> PageAsync(HttpClient client, string path) => WebUtility.HtmlDecode(await client.GetStringAsync(path));

    /// <summary>The rows of the page's comparisons, as "label: before > saved", with a * when marked.</summary>
    private static List<string> Compared(string page) =>
        [.. Regex.Matches(page, "<tr(?<mark> class=\"is-changed\")?><th scope=\"row\">(?<label>[^<]+)</th><td>(?<before>[^<]*)</td><td>(?<saved>[^<]*)</td></tr>")
            .Select(m => $"{m.Groups["label"].Value}: {m.Groups["before"].Value} > {m.Groups["saved"].Value}{(m.Groups["mark"].Success ? " *" : "")}")];

    private static ResolvedRow Suggested(string name, decimal grams, Per100g per100, int? food, string? matched) =>
        new(name, grams, per100, food, matched, Confidence.High, [], null, null);

    private async Task<ParseRun> RunAsync(string text, ParseCorrection corrections, IReadOnlyList<ResolvedRow> suggested, IReadOnlyList<SavedRow>? saved)
    {
        var run = new ParseRun
        {
            UserId = await fixture.CreateUserAsync(), CreatedAt = DateTimeOffset.UtcNow, Text = text, AiModel = "some/parser", ParserMs = 900, MatchMs = 100, TotalMs = 1100,
            Parsed = "[]", Resolved = FeedbackJson.Write(suggested), Saved = saved is null ? null : FeedbackJson.Write(saved), Corrections = corrections,
            ConfirmedAt = saved is null ? null : DateTimeOffset.UtcNow,
        };
        await using var db = fixture.CreateContext(null);
        db.ParseRuns.Add(run);
        await db.SaveChangesAsync();
        return run;
    }

    [Fact]
    public async Task A_parse_shows_what_was_suggested_beside_what_was_saved_and_marks_what_differs()
    {
        var food = new FoodItem { Name = $"Rye bread {Guid.NewGuid():N}", Source = FoodSource.Manual, KcalPer100g = 250 };
        await using (var db = fixture.CreateContext(null))
        {
            db.FoodItems.Add(food);
            await db.SaveChangesAsync();
        }

        Per100g egg = new(143, 12.6m, 0.7m, 9.5m), toast = new(290, 9, 50, 4), rye = new(250, 9, 48, 3.3m), jam = new(260, 0, 65, 0);
        var run = await RunAsync("two eggs, toast and jam", ParseCorrection.MatchChanged | ParseCorrection.GramsChanged | ParseCorrection.Removed,
            [Suggested("Eggs", 110, egg, 1, "Egg, whole, raw"), Suggested("Toast", 30, toast, 2, "Bread, white"), Suggested("Jam", 20, jam, null, null)],
            [new(true, "Eggs", 110, egg, 1, ParseCorrection.None), new(true, "Toast", 60, rye, food.Id, ParseCorrection.MatchChanged | ParseCorrection.GramsChanged), new(false, "Jam", 20, jam, null, ParseCorrection.Removed)]);

        var page = await PageAsync(await AdminTests.UnlockedDevAsync(app), $"/admin/parses/{run.Id}");

        page.Should().Contain("“two eggs, toast and jam”").And.Contain("Egg, whole, raw, 110 g, 157 kcal").And.Contain("Saved as suggested");
        page.Should().Contain("AI estimate, 20 g, 52 kcal").And.Contain("Left out");
        Compared(page).Should().Equal(
            $"Food: Bread, white > {food.Name} *", "Amount: 30 g > 60 g *", "Energy: 87 kcal > 150 kcal *",
            "kcal/100 g: 290 > 250 *", "Carbs/100 g: 50 g > 48 g *", "Fat/100 g: 4 g > 3.3 g *");
        page.Should().Contain("some/parser, 0.9\u00a0s").And.Contain("1.1\u00a0s").And.Contain($"href=\"/admin/foods/{food.Id}?from=parses%2F{run.Id}\"", "the food it was saved as can be corrected from here");
    }

    [Fact]
    public async Task The_parses_shown_first_are_those_corrected_or_rated_down()
    {
        var admin = await AdminTests.UnlockedDevAsync(app);
        Per100g oats = new(380, 13, 60, 7);
        var (kept, changed) = ($"kept {Guid.NewGuid():N}", $"changed {Guid.NewGuid():N}");
        await RunAsync(kept, ParseCorrection.None, [Suggested("Oats", 50, oats, 1, "Oats")], [new(true, "Oats", 50, oats, 1, ParseCorrection.None)]);
        var corrected = await RunAsync(changed, ParseCorrection.GramsChanged, [Suggested("Oats", 50, oats, 1, "Oats")], [new(true, "Oats", 80, oats, 1, ParseCorrection.GramsChanged)]);

        (await PageAsync(admin, "/admin/parses")).Should().Contain(changed).And.NotContain(kept).And.Contain($"href=\"/admin/parses/{corrected.Id}\"").And.Contain("flagged=true\"");
        var all = await PageAsync(admin, "/admin/parses?flagged=false");
        all.Should().Contain(changed).And.Contain(kept).And.Contain($"href=\"/admin/parses/{corrected.Id}?flagged=false\"", "an opened one keeps the list as it was");
        (await PageAsync(admin, $"/admin/parses/{corrected.Id}?flagged=false")).Should().Contain(kept).And.Contain("class=\"topbar-back\" href=\"/admin/parses?flagged=false\"");
    }

    [Fact]
    public async Task Parses_and_label_scans_are_read_one_after_the_other_as_their_list_is_filtered()
    {
        var admin = await AdminTests.UnlockedDevAsync(app);
        Per100g oats = new(380, 13, 60, 7);
        Task<ParseRun> Meal(ParseCorrection corrections) => RunAsync("oats", corrections, [Suggested("Oats", 50, oats, 1, "Oats")], [new(true, "Oats", 60, oats, 1, corrections)]);
        var (last, kept, first) = (await Meal(ParseCorrection.GramsChanged), await Meal(ParseCorrection.None), await Meal(ParseCorrection.GramsChanged));
        var scans = Enumerable.Range(0, 2).Select(i => new LabelScan { UserId = first.UserId, CreatedAt = DateTimeOffset.UtcNow.AddSeconds(i), Model = "some/reader", Error = "No table." }).ToList();
        await using (var db = fixture.CreateContext(null))
        {
            db.LabelScans.AddRange(scans);
            await db.SaveChangesAsync();
        }

        static string Next(string url) => $"href=\"{url}\" aria-label=\"Next\"";
        (await PageAsync(admin, $"/admin/parses/{first.Id}")).Should().Contain(Next($"/admin/parses/{last.Id}"), "the one saved as suggested isn't among the problems").And.MatchRegex(@">1 of \d+<");
        (await PageAsync(admin, $"/admin/parses/{first.Id}?flagged=false")).Should().Contain(Next($"/admin/parses/{kept.Id}?flagged=false"));
        (await PageAsync(admin, $"/admin/parses/{kept.Id}")).Should().NotContain("aria-label=\"Next\"", "it isn't in the list");
        (await PageAsync(admin, $"/admin/parses/{first.Id}?from=swaps%2F1%2F2")).Should().NotContain("aria-label=\"Next\"", "it goes back to the swap");
        (await PageAsync(admin, $"/admin/labels/{scans[1].Id}?show=Failed")).Should().Contain(Next($"/admin/labels/{scans[0].Id}?show=Failed"));
    }

    [Fact]
    public void The_last_of_a_list_has_no_next_and_a_list_that_stops_says_so()
    {
        static string Url(string id) => "/" + id;
        AdminNext.Of(["a", "b"], "b", Url).Should().Be(new AdminNext(2, "2", null));
        AdminNext.Of(["a", "b"], "a", Url, most: 2).Should().Be(new AdminNext(1, "2+", "/b"));
        AdminNext.Of(["a"], "a", Url).Should().BeNull();
        AdminNext.Of(["a", "b"], "c", Url).Should().BeNull();
    }

    [Fact]
    public async Task A_label_scan_shows_what_was_read_beside_what_was_saved()
    {
        var scan = new LabelScan
        {
            UserId = await fixture.CreateUserAsync(), CreatedAt = DateTimeOffset.UtcNow, Model = "some/reader", LatencyMs = 1900, Edited = true, Reading = """{"energy_kcal":62}""",
            Values = """{"name":"Yoghurt","kcal":62,"protein":3.4,"carbs":4.7,"fat":3.2,"converted":0,"notes":["Read in kJ."],"warnings":[],"unit":"Grams"}""",
            Saved = """{"kcalPer100g":64,"proteinPer100g":3.4,"carbsPer100g":4.7,"fatPer100g":3.2,"defaultServingGrams":150,"unit":"Grams"}""",
        };
        await using (var db = fixture.CreateContext(null))
        {
            db.LabelScans.Add(scan);
            await db.SaveChangesAsync();
        }

        var page = await PageAsync(await AdminTests.UnlockedDevAsync(app), $"/admin/labels/{scan.Id}");

        Compared(page).Should().Equal("Energy: 62 kcal > 64 kcal *", "Protein: 3.4 g > 3.4 g", "Carbs: 4.7 g > 4.7 g", "Fat: 3.2 g > 3.2 g", "Serving: empty > 150 g *");
        page.Should().Contain("Saved with changes").And.Contain("Values per 100 g").And.Contain("Read in kJ.");
    }

    [Theory]
    [InlineData("""{"kcal":62,"converted":0,"category":"DairyAndEggs"}""", """{"kcalPer100g":62,"category":"Drinks"}""", "Category: DairyAndEggs > Drinks *")]
    [InlineData("""{"kcal":62,"converted":0,"category":"DairyAndEggs"}""", null, "Category: DairyAndEggs > DairyAndEggs")]
    [InlineData("""{"kcal":62,"converted":0}""", """{"kcalPer100g":62}""", null)]
    public void A_label_scans_page_compares_the_category_when_there_is_one(string values, string? saved, string? expected)
    {
        var row = new LabelScanRow(1, DateTimeOffset.UtcNow, "?", "m", 1, null, saved is not null, false, 1);

        var category = LabelDetails.Of(new LabelScanDetail(row, null, values, saved, null)).Values.SingleOrDefault(v => v.Label == "Category");

        (category is null ? null : $"Category: {category.Suggested} > {category.Saved}{(category.Suggested == category.Saved ? "" : " *")}").Should().Be(expected);
    }

    [Fact]
    public void Saved_label_values_keep_the_names_they_are_stored_under()
    {
        var food = new FoodItem { KcalPer100g = 64, ProteinPer100g = 3.4m, CarbsPer100g = 4.7m, FatPer100g = 3.2m, SaturatedFatPer100g = 2, DefaultServingGrams = 150, Unit = FoodUnit.Millilitres, Category = FoodCategory.Drinks };
        const string stored = """{"kcalPer100g":64,"proteinPer100g":3.4,"carbsPer100g":4.7,"fatPer100g":3.2,"saturatedFatPer100g":2,"fiberPer100g":null,"defaultServingGrams":150,"unit":"Millilitres","category":"Drinks"}""";
        JsonSerializer.Serialize(SavedLabelValues.From(food), LabelScanService.Json).Should().Be(stored);
        JsonSerializer.Deserialize<SavedLabelValues>(stored, LabelScanService.Json).Should().Be(SavedLabelValues.From(food));

        // Scans saved before the category was kept.
        var before = stored.Replace(",\"category\":\"Drinks\"", "");
        JsonSerializer.Deserialize<SavedLabelValues>(before, LabelScanService.Json)!.Category.Should().BeNull();
    }

    [Fact]
    public async Task A_food_swapped_for_the_same_other_one_is_counted_and_leads_to_the_meals_and_the_food()
    {
        FoodItem Food(string name, decimal kcal) => new() { Name = $"{name} {Guid.NewGuid():N}", Source = FoodSource.Manual, KcalPer100g = kcal };
        var (suggested, chosen, cooked) = (Food("Skyr", 63), Food("Quark", 70), Food("Kefir", 41));
        await using (var db = fixture.CreateContext(null))
        {
            db.FoodItems.AddRange(suggested, chosen, cooked);
            await db.SaveChangesAsync();
        }

        Per100g skyr = new(63, 11, 4, 0.2m), quark = new(70, 12, 4, 0.2m);
        ResolvedRow Row(string typed) => Suggested("Skyr", 100, skyr, suggested.Id, suggested.Name) with { Typed = typed };
        SavedRow Saved(FoodItem food, ParseCorrection corrections) => new(true, "Quark", 100, quark, food.Id, corrections);
        var first = await RunAsync("извара и чай", ParseCorrection.MatchChanged, [Row("извара")], [Saved(chosen, ParseCorrection.MatchChanged)]);
        var second = await RunAsync("извара", ParseCorrection.MatchChanged, [Row("извара")], [Saved(chosen, ParseCorrection.MatchChanged)]);
        await RunAsync("cooked", ParseCorrection.StateChanged, [Row("cooked")], [Saved(cooked, ParseCorrection.StateChanged)]);

        var admin = await AdminTests.UnlockedDevAsync(app);
        var key = $"{suggested.Id}/{chosen.Id}";
        var list = await PageAsync(admin, "/admin/swaps");
        Regex.Match(list, $"href=\"/admin/swaps/{key}\".*?</a>", RegexOptions.Singleline).Value.Should().Contain(suggested.Name).And.Contain(chosen.Name).And.Contain(">2<");
        list.Should().NotContain($"/{cooked.Id}\"", "cooked or raw was only answered");

        var from = Uri.EscapeDataString($"swaps/{key}");
        var pair = await PageAsync(admin, $"/admin/swaps/{key}");
        pair.Should().Contain("2 times by 2 people").And.Contain("“извара”").And.Contain($"href=\"/admin/foods/{suggested.Id}?from={from}\"");
        pair.IndexOf($"/admin/parses/{second.Id}?from={from}", StringComparison.Ordinal).Should().BePositive().And.BeLessThan(pair.IndexOf($"/admin/parses/{first.Id}?from={from}", StringComparison.Ordinal));
        (await PageAsync(admin, $"/admin/parses/{first.Id}?from={from}")).Should().Contain($"class=\"topbar-back\" href=\"/admin/swaps/{key}\"").And.Contain("<span>Swap</span>");
        (await admin.GetAsync($"/admin/swaps/{suggested.Id}/{cooked.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var output = new StringWriter();
        (await Plate.Web.Cli.FeedbackCommand.RunAsync(app.Services, ["feedback", "swaps", "--since", "1d"], output)).Should().Be(0);
        output.ToString().Should().Contain($"2 by 2: {suggested.Name} (#{suggested.Id}) -> {chosen.Name} (#{chosen.Id}), parses {second.Id}, {first.Id}");

        await using (var db = fixture.CreateContext(null))
        {
            await db.ParseRuns.IgnoreQueryFilters().Where(r => r.Id == first.Id).ExecuteUpdateAsync(r => r.SetProperty(x => x.FromPhoto, true));
        }

        pair = await PageAsync(admin, $"/admin/swaps/{key}");
        Regex.Count(pair, "“извара”").Should().Be(1, "nobody typed what a photo was read as");
        pair.Should().Contain("from a photo · ");
    }

    [Fact]
    public async Task After_a_correction_the_foods_that_were_searched_for_are_shown_again()
    {
        var food = new FoodItem { Name = $"Ayran {Guid.NewGuid():N}", Source = FoodSource.Manual, KcalPer100g = 38 };
        await using (var db = fixture.CreateContext(null))
        {
            db.FoodItems.Add(food);
            await db.SaveChangesAsync();
        }

        var admin = await AdminTests.UnlockedDevAsync(app);
        var path = $"/admin/foods/{food.Id}?q=ayran%20x";
        var page = await admin.GetStringAsync(path);
        page.Should().Contain($"action=\"{path}\"").And.Contain($"action=\"/admin/foods/{food.Id}/remove?q=ayran%20x\"");
        var token = await AppFactory.TokenAsync(admin, path);
        var saved = await AppFactory.PostAsync(admin, path, token, new() { ["name"] = food.Name, ["unit"] = "Grams", ["kcal"] = "40", ["protein"] = "2", ["carbs"] = "3", ["fat"] = "1" });
        AppFactory.IsRedirectTo(saved, "/admin/food?q=ayran%20x").Should().BeTrue();

        // Opened from another page, both lead back to that one.
        var opened = await PageAsync(admin, $"/admin/foods/{food.Id}?from=parses%2F7");
        var remove = $"/admin/foods/{food.Id}/remove?&from=parses%2F7";
        opened.Should().Contain($"action=\"{remove}\"");
        AppFactory.IsRedirectTo(await AppFactory.PostAsync(admin, remove, token), "/admin/parses/7").Should().BeTrue();
    }

    [Fact]
    public async Task People_says_the_day_somebody_last_did_something_and_never_what()
    {
        var now = DateTimeOffset.UtcNow;
        var ids = new List<string>();
        for (var i = 0; i < 5; i++)
        {
            ids.Add(await fixture.CreateUserAsync());
        }

        var (food, set, scale, asked, idle) = (ids[0], ids[1], ids[2], ids[3], ids[4]);
        await using (var db = fixture.CreateContext(null))
        {
            db.FoodLog.AddRange(
                new FoodLogEntry { UserId = food, Date = DateOnly.FromDateTime(now.UtcDateTime), CreatedAt = now.AddDays(-9), Description = "Secret soup", Grams = 1 },
                new FoodLogEntry { UserId = food, Date = DateOnly.FromDateTime(now.UtcDateTime), CreatedAt = now.AddDays(-2), DeletedAt = now, Description = "Secret soup", Grams = 1 });
            var exercise = new Exercise { Name = $"Row {Guid.NewGuid():N}" };
            db.Sessions.Add(new WorkoutSession { UserId = set, StartedAt = now.AddDays(-4), Exercises = [new SessionExercise { Exercise = exercise, Sets = [new SetEntry { SetNumber = 1, Reps = 5, WeightKg = 1, CompletedAt = now.AddDays(-4) }] }] });
            db.Bodyweights.Add(new BodyweightEntry { UserId = scale, Date = DateOnly.FromDateTime(now.UtcDateTime).AddDays(-6), WeightKg = 80 });
            db.AiCalls.Add(new AiCall { UserId = asked, At = now.AddDays(-8), Task = "parser" });
            await db.SaveChangesAsync();
        }

        var admin = await AdminTests.UnlockedDevAsync(app);
        using var scope = app.Services.CreateScope();
        var people = await scope.ServiceProvider.GetRequiredService<PeopleAdmin>().ListAsync(default);

        // Around midnight a time and its day in the developer's zone can be a day apart.
        void Day(string id, int ago) => people.Single(p => p.Id == id).LastActive!.Value.DayNumber.Should().BeInRange(DateOnly.FromDateTime(now.UtcDateTime).DayNumber - ago, DateOnly.FromDateTime(now.UtcDateTime).DayNumber - ago + 1);
        Day(food, 2); // deleted since, but they were there
        Day(set, 4);
        people.Single(p => p.Id == scale).LastActive.Should().Be(DateOnly.FromDateTime(now.UtcDateTime).AddDays(-6));
        Day(asked, 8);
        people.Single(p => p.Id == idle).LastActive.Should().BeNull();
        people.Where(p => ids.Contains(p.Id)).Select(p => p.Id).Should().Equal(food, set, scale, asked, idle);

        var page = await PageAsync(admin, "/admin/people");
        page.Should().Contain("Nothing logged yet").And.NotContain("Secret soup");
        (await PageAsync(admin, $"/admin/users/{food}")).Should().Contain("active ").And.NotContain("Secret soup");
    }

    [Fact]
    public async Task Open_invites_stand_above_the_accounts_and_ended_ones_on_the_page_that_makes_them()
    {
        var admin = await AdminTests.UnlockedDevAsync(app);
        using var scope = app.Services.CreateScope();
        var invites = scope.ServiceProvider.GetRequiredService<InviteAdmin>();
        var (open, revoked) = ($"open {Guid.NewGuid():N}", $"revoked {Guid.NewGuid():N}");
        await invites.CreateAsync(null, open, 7, default);
        await invites.RevokeAsync((await invites.CreateAsync(null, revoked, 7, default)).Invite.Id, default);

        var people = await PageAsync(admin, "/admin/people");
        people.Should().Contain(open).And.NotContain(revoked);
        people.IndexOf(open, StringComparison.Ordinal).Should().BeLessThan(people.IndexOf(">Accounts ", StringComparison.Ordinal));
        var form = await PageAsync(admin, "/admin/invites");
        form[form.IndexOf("<h1", StringComparison.Ordinal)..].Should().Contain(revoked).And.NotContain(open).And.Contain("Make a link");
    }
}
