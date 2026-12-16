using System.Net;
using System.Text.RegularExpressions;
using FluentAssertions;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Web.Features.Feedback;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Tests;

/// <summary>Every parse is recorded with what was suggested, and confirming records what was saved (SPEC 11).</summary>
public partial class ParseRunTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task A_parse_records_the_parsed_items_and_the_match_with_its_candidates()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        var outcome = await s.ParseRuns.ParseAsync("200g chicken breast raw, a banana", default);

        outcome.RunId.Should().NotBeNull();
        var run = await s.Db.ParseRuns.SingleAsync(r => r.Id == outcome.RunId);
        run.Text.Should().Be("200g chicken breast raw, a banana");
        run.AiModel.Should().Be("fake");
        run.Saved.Should().BeNull();
        var resolved = FeedbackJson.Read<List<ResolvedRow>>(run.Resolved)!;
        resolved.Should().HaveCount(2);
        resolved[0].FoodItemId.Should().Be(outcome.Items[0].FoodItemId);
        resolved[0].Match!.Top.Should().NotBeEmpty().And.HaveCountLessThanOrEqualTo(5);
        resolved[0].Match!.Top[0].Id.Should().Be(outcome.Items[0].FoodItemId!.Value, "the ranking's top candidate is the match");
        FeedbackJson.Read<List<ParsedFoodItem>>(run.Parsed)!.Select(p => p.Grams).Should().Equal(200m, 100m);
    }

    [Fact]
    public void Reads_the_persisted_review_fields()
    {
        const string json = """
            {"description":"Rice","per100":{"kcal":100},"confidence":"High","notes":[],
             "typed":"my rice","state":"Cooked","reviewNotes":[{"format":"{0} g","args":["125"]}],"liquid":true,
             "review":{"id":"a6ef7889-93c2-4204-a691-a714c85e70b7","date":"2026-10-04","meal":"Lunch",
                       "warning":{"format":"Check {0}","args":["rice"]}}}
            """;
        var row = FeedbackJson.Read<ResolvedRow>(json)!;
        row.Typed.Should().Be("my rice");
        row.State.Should().Be(FoodState.Cooked);
        row.ReviewNotes!.Single().ToString().Should().Be("125 g");
        row.Review!.Id.Should().Be(Guid.Parse("a6ef7889-93c2-4204-a691-a714c85e70b7"));
        row.Review.Date.Should().Be(new DateOnly(2026, 10, 4));
        row.Review.Meal.Should().Be(Plate.Core.Domain.Meal.Lunch);
        row.Review.Warning!.ToString().Should().Be("Check rice");
        row.Liquid.Should().BeTrue();
    }

    [Fact]
    public async Task A_matched_row_is_named_as_the_database_food_and_an_estimate_as_typed()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        await s.Db.FoodShortNames.ExecuteDeleteAsync();

        var outcome = await s.ParseRuns.ParseAsync("200g chicken breast raw, 50g zzqx", default);

        var chicken = outcome.Items[0];
        chicken.Description.Should().Be(chicken.MatchedName).And.Contain("raw");
        chicken.Typed.Should().Be("chicken breast raw");
        chicken.State.Should().Be(FoodState.Raw);
        outcome.Items[1].FoodItemId.Should().BeNull();
        outcome.Items[1].Description.Should().Be("Zzqx", "an estimate is named as typed, starting with a capital");
        outcome.Items[1].Typed.Should().Be("zzqx");
        s.Namer.Calls.Should().ContainSingle().Which.Should().ContainSingle("only matched rows are named")
            .Which.DatabaseName.Should().Be(chicken.MatchedName);
    }

    [Fact]
    public async Task A_fitting_short_name_replaces_the_database_name_and_a_misleading_one_does_not()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        await s.Db.FoodShortNames.ExecuteDeleteAsync();
        try
        {
            s.Namer.Answer = _ => [new FoodName("Chicken breast", "Raw"), new FoodName("Bananas, boiled", "boiled")];

            var outcome = await s.ParseRuns.ParseAsync("200g chicken breast raw, a banana", default);

            outcome.Items[0].Description.Should().Be("Chicken breast");
            outcome.Items[0].Status.Should().Be("raw");
            outcome.Items[1].Description.Should().Be(outcome.Items[1].MatchedName, "a raw banana can't be named boiled");
            outcome.Items[1].Status.Should().BeNull("nor given the status boiled; the view then shows raw from the database name");
            var run = await s.Db.ParseRuns.SingleAsync(r => r.Id == outcome.RunId);
            var resolved = FeedbackJson.Read<List<ResolvedRow>>(run.Resolved)!;
            resolved[0].Description.Should().Be("Chicken breast");
            resolved[0].Status.Should().Be("raw");
            resolved[1].Proposed.Should().Be(new FoodName("Bananas, boiled", "boiled"), "a rejected answer is kept for feedback");

            // Rejected answers are never cached; accepted ones are cached and skip the namer on repeat parses.
            (await s.Db.FoodShortNames.CountAsync(x => x.FoodItemId == outcome.Items[1].FoodItemId)).Should().Be(0);
            var second = await s.ParseRuns.ParseAsync("200g chicken breast raw", default);
            second.Items[0].Description.Should().Be("Chicken breast");
            second.Items[0].Status.Should().Be("raw");
            s.Namer.Calls.Should().ContainSingle("the second parse served chicken breast from the short-name cache");
            (await s.Db.ParseRuns.SingleAsync(r => r.Id == second.RunId)).NamerMs.Should().Be(0);
        }
        finally
        {
            await s.Db.FoodShortNames.ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task Short_plain_foods_skip_the_namer_and_renamed_foods_invalidate_cached_short_names()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var tag = Guid.NewGuid().ToString("N")[..6];
        var shortFood = new FoodItem
        {
            OwnerUserId = s.UserId, Name = $"Plain honey {tag}", KcalPer100g = 304, ProteinPer100g = 0.3m, CarbsPer100g = 82.4m, FatPer100g = 0, Source = FoodSource.Manual,
        };
        var longFood = new FoodItem
        {
            OwnerUserId = s.UserId, Name = $"Custom yogurt {tag}, plain, whole milk, unsweetened", KcalPer100g = 62, ProteinPer100g = 3.5m, CarbsPer100g = 4.5m, FatPer100g = 3.6m, Source = FoodSource.Manual,
        };
        s.Db.FoodItems.AddRange(shortFood, longFood);
        await s.Db.SaveChangesAsync();

        var plain = await s.ParseRuns.ParseAsync($"50g Plain honey {tag}", default);
        plain.Items.Single().FoodItemId.Should().Be(shortFood.Id);
        s.Namer.Calls.Should().BeEmpty("a short plain name with no commas or state needs no namer call");

        s.Namer.Answer = _ => [new FoodName($"Yogurt {tag}", null)];
        var first = await s.ParseRuns.ParseAsync($"200g Custom yogurt {tag}", default);
        first.Items.Single().Description.Should().Be($"Yogurt {tag}");
        s.Namer.Calls.Should().ContainSingle();

        // Renaming the underlying food changes SourceName and forces a fresh namer call.
        longFood.Name = $"Custom yogurt {tag}, lowfat, strained, unsweetened";
        await s.Db.SaveChangesAsync();
        s.Namer.Answer = _ => [new FoodName($"Lowfat yogurt {tag}", null)];

        var refreshed = await s.ParseRuns.ParseAsync($"200g Custom yogurt {tag}", default);
        refreshed.Items.Single().Description.Should().Be($"Lowfat yogurt {tag}");
        s.Namer.Calls.Should().HaveCount(2);
    }

    [Fact]
    public async Task Confirming_stores_what_was_saved_and_what_changed()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var outcome = await s.ParseRuns.ParseAsync("200g chicken breast raw, a banana", default);
        var chicken = outcome.Items[0];
        var banana = outcome.Items[1];

        var runId = await s.ParseRuns.ConfirmAsync(outcome.RunId, [
            new SavedItem(true, chicken.Description, 300, chicken.Per100, chicken.FoodItemId),
            new SavedItem(false, banana.Description, banana.Grams, banana.Per100, banana.FoodItemId),
        ], default);
        await s.Db.SaveChangesAsync();

        runId.Should().Be(outcome.RunId);
        var run = await s.Db.ParseRuns.SingleAsync(r => r.Id == runId);
        run.Corrections.Should().Be(ParseCorrection.GramsChanged | ParseCorrection.Removed);
        run.ConfirmedAt.Should().NotBeNull();
        FeedbackJson.Read<List<SavedRow>>(run.Saved)!.Select(r => r.Corrections).Should().Equal(ParseCorrection.GramsChanged, ParseCorrection.Removed);
    }

    [Fact]
    public async Task Answering_cooked_or_raw_records_state_changed_and_digest_breaks_down_item_corrections()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var since = DateTimeOffset.UtcNow;
        var rice = await s.ParseRuns.ParseAsync("200 г басмати ориз", default);
        var row = rice.Items.Single();
        row.Choice.Should().NotBeNull();
        var other = row.Choice!.Other;
        await s.ParseRuns.ConfirmAsync(rice.RunId, [new SavedItem(true, other.Name, row.Grams, other.Per100, other.Id)], default);

        var banana = await s.ParseRuns.ParseAsync("a banana", default);
        var b = banana.Items.Single();
        await s.ParseRuns.ConfirmAsync(banana.RunId, [new SavedItem(true, b.Description, b.Grams + 80, b.Per100, b.FoodItemId)], default);
        await s.Db.SaveChangesAsync();

        var riceRun = await s.Db.ParseRuns.SingleAsync(r => r.Id == rice.RunId);
        riceRun.Corrections.Should().Be(ParseCorrection.StateChanged);

        var admin = new FeedbackAdmin(s.Db, TimeProvider.System, new Plate.Web.Features.Admin.AdminAuditLog(s.Db, new Microsoft.AspNetCore.Http.HttpContextAccessor(), TimeProvider.System));
        var digest = await admin.DigestAsync(since, default);
        digest.Corrected.Should().Be(1, "the state-choice-only run is not a model correction");
        digest.ParseBreakdown.Should().Be(new ParseCorrectionBreakdown(TotalItems: 2, Untouched: 0, GuessedAmountFixed: 1, StatedAmountFixed: 0, FoodErrors: 0, StateChosen: 1));
        (await admin.ParsesAsync(since, flaggedOnly: true, 20, default))
            .Select(r => r.Id).Should().Equal(banana.RunId!.Value);
    }

    [Fact]
    public async Task Another_users_run_or_none_is_ignored_without_failing()
    {
        await using var owner = new UserScope(fixture, await fixture.CreateUserAsync());
        var outcome = await owner.ParseRuns.ParseAsync("a banana", default);
        await using var other = new UserScope(fixture, await fixture.CreateUserAsync());

        (await other.ParseRuns.ConfirmAsync(outcome.RunId, [], default)).Should().BeNull();
        (await other.ParseRuns.ConfirmAsync(null, [], default)).Should().BeNull();
        (await other.ParseRuns.ConfirmAsync(int.MaxValue, [], default)).Should().BeNull();
    }

    [Fact]
    public async Task Saved_entries_link_to_their_run_through_the_web_flow()
    {
        using var app = new AppFactory(fixture);
        var (client, email) = await app.SignedInClientAsync();
        var token = await AppFactory.TokenAsync(client, "/food/add");

        var confirm = await AppFactory.PostAsync(client, "/food/parse", token, new() { ["date"] = "2026-10-04", ["meal"] = "Lunch", ["text"] = "150g banana" });
        confirm.StatusCode.Should().Be(HttpStatusCode.OK);
        var address = confirm.Headers.GetValues("HX-Push-Url").Single();
        var original = await confirm.Content.ReadAsStringAsync();
        var html = await client.GetStringAsync(address);
        var (other, _) = await app.SignedInClientAsync();
        (await other.GetAsync(address)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var requestId = Regex.Match(html, """name="requestId" value="([0-9a-f-]+)""").Groups[1].Value;
        Guid.Parse(requestId).Should().NotBeEmpty();
        original.Should().Contain(requestId);

        var runId = RunIdField().Match(html).Groups[1].Value;
        runId.Should().NotBeEmpty();

        // Submit the suggestion exactly as shown: nothing was corrected.
        var fields = new Dictionary<string, string> { ["requestId"] = requestId, ["date"] = "2026-10-04", ["meal"] = "Lunch", ["aiModel"] = "fake", ["parseRunId"] = runId, ["items[0].Include"] = "true" };
        foreach (var name in new[] { "Grams", "Kcal", "Protein", "Carbs", "Fat", "FoodItemId", "Status" })
        {
            fields[$"items[0].{name}"] = System.Net.WebUtility.HtmlDecode(Regex.Match(html, $"name=\"items\\[0\\]\\.{name}\" value=\"([^\"]*)\"").Groups[1].Value);
        }
        // The name is a growing text area, so its value is its content.
        fields["items[0].Description"] = System.Net.WebUtility.HtmlDecode(Regex.Match(html, "name=\"items\\[0\\]\\.Description\"[^>]*>([^<]*)</textarea>").Groups[1].Value);
        fields["items[0].Description"].Should().NotBeEmpty();

        AppFactory.IsRedirectTo(await AppFactory.PostAsync(client, "/food/confirm", token, fields), "/food").Should().BeTrue();

        await using var db = fixture.CreateContext(null);
        var entry = await db.FoodLog.IgnoreQueryFilters().SingleAsync(e => e.ParseRunId == int.Parse(runId));
        var run = await db.ParseRuns.IgnoreQueryFilters().SingleAsync(r => r.Id == entry.ParseRunId);
        run.ConfirmedAt.Should().NotBeNull();
        run.Corrections.Should().Be(ParseCorrection.None);
        entry.Description.Should().StartWith("Bananas", "the row was named after the database food");
        entry.Status.Should().Be("raw", "without a namer the status comes from the database name");
        email.Should().NotBeEmpty();
    }

    [Fact]
    public async Task Returning_from_check_foods_keeps_the_typed_text_for_that_account_only()
    {
        using var app = new AppFactory(fixture);
        var (client, _) = await app.SignedInClientAsync();
        var token = await AppFactory.TokenAsync(client, "/food/add");

        var confirm = await AppFactory.PostAsync(client, "/food/parse", token, new() { ["date"] = "2026-10-04", ["meal"] = "Lunch", ["text"] = "150g banana\n200g chicken breast" });
        var html = await confirm.Content.ReadAsStringAsync();
        var backHref = System.Net.WebUtility.HtmlDecode(Regex.Match(html, """class="topbar-back" href="([^"]+)""").Groups[1].Value);
        backHref.Should().Contain("tab=text").And.Contain("from=");

        var returned = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync(backHref));
        returned.Should().Contain("150g banana\n200g chicken breast");

        var (other, _) = await app.SignedInClientAsync();
        (await other.GetStringAsync(backHref)).Should().NotContain("150g banana", "another account must never see this text");
    }

    [GeneratedRegex("name=\"parseRunId\" value=\"(\\d+)\"")]
    private static partial Regex RunIdField();
}
