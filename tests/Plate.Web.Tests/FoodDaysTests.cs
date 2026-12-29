using FluentAssertions;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Core.Time;
using Plate.Web.Features;
using Plate.Web.Features.Food;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Tests;

/// <summary>Future days can't be logged; past days show the targets in force then (SPEC 7 Food, Phase 11).</summary>
public class FoodDaysTests(AppFixture host) : IClassFixture<AppFixture>
{
    private readonly PostgresFixture fixture = host.Db;
    private readonly AppFactory app = host.App;

    private static DateOnly Today => UserClock.Today(DateTimeOffset.UtcNow, UserProfile.DefaultTimeZoneId);

    [Fact]
    public async Task Nothing_can_be_logged_on_a_future_day()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var tomorrow = Today.AddDays(1);
        var oats = new Per100g(380, 13, 60, 7);

        await s.Invoking(x => x.FoodLog.AddAsync([new NewEntry(tomorrow, Meal.Breakfast, "Oats", 80, oats, null, EntrySource.Manual)], default))
            .Should().ThrowAsync<ValidationException>();
        await s.Invoking(x => x.FoodLog.AddQuickAsync(tomorrow, Meal.Lunch, "Wrap", 500, 30, 50, 15, null, null, default))
            .Should().ThrowAsync<ValidationException>();
        await s.Invoking(x => x.FoodLog.CopyMealAsync(Today, tomorrow, Meal.Lunch, default))
            .Should().ThrowAsync<ValidationException>();

        await s.FoodLog.AddQuickAsync(Today, Meal.Lunch, "Wrap", 500, 30, 50, 15, null, null, default);
        var meal = await s.SavedMeals.SaveFromMealAsync(Today, Meal.Lunch, "Usual lunch", default);
        await s.Invoking(x => x.SavedMeals.LogAsync(meal.Id, tomorrow, Meal.Lunch, [null], default))
            .Should().ThrowAsync<ValidationException>();
        (await s.Db.FoodLog.CountAsync()).Should().Be(1, "only today's entry was saved");
    }

    [Fact]
    public async Task The_food_pages_send_a_future_day_back_to_today()
    {
        var (client, _) = await app.SignedInClientAsync();
        var tomorrow = Today.AddDays(1).ToString("yyyy-MM-dd");

        AppFactory.IsRedirectTo(await client.GetAsync($"/food?date={tomorrow}"), "/food").Should().BeTrue();
        AppFactory.IsRedirectTo(await client.GetAsync($"/food/add?date={tomorrow}&meal=Lunch"), "/food").Should().BeTrue();
        var page = await client.GetStringAsync("/food");
        page.Should().NotContain("aria-label=\"Next day\"", "today has no next day to go to");
    }

    [Fact]
    public async Task A_past_day_uses_the_estimate_in_force_that_day()
    {
        var (client, userId) = await app.SignedInUserAsync();
        await using var s = new UserScope(fixture, userId);
        await s.Db.Profiles.Where(p => p.UserId == userId).ExecuteUpdateAsync(p => p
            .SetProperty(x => x.Sex, Sex.Male).SetProperty(x => x.BirthYear, 1990).SetProperty(x => x.HeightCm, 180).SetProperty(x => x.Goal, Goal.Maintain));
        await s.Bodyweights.SetAsync(Today.AddDays(-10), 80, default);
        s.Db.MaintenanceEstimates.Add(new MaintenanceEstimate
        {
            UserId = userId, CalculatedOn = Today.AddDays(-5), EstimatedTdeeKcal = 2600, TargetKcal = 2600, TargetProteinG = 144,
            DaysOfData = 0, LoggingCompleteness = 0, Method = MaintenanceMethod.Initial,
        });
        await s.Db.SaveChangesAsync();

        var withTarget = await client.GetStringAsync($"/food?date={Today.AddDays(-2):yyyy-MM-dd}");
        withTarget.Should().Contain("of 2600");

        var before = await client.GetStringAsync($"/food?date={Today.AddDays(-8):yyyy-MM-dd}");
        before.Should().Contain("Targets start on").And.NotContain("of 2600");
    }

    [Fact]
    public async Task Copy_yesterday_is_offered_only_for_meals_yesterday_has()
    {
        var (client, userId) = await app.SignedInUserAsync();
        System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/food")).Should().NotContain("Copy yesterday's");

        await using var s = new UserScope(fixture, userId);
        await s.FoodLog.AddQuickAsync(Today.AddDays(-1), Meal.Lunch, "Wrap", 500, 30, 50, 15, null, null, default);

        var page = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/food"));
        page.Should().Contain("Copy yesterday's lunch").And.NotContain("Copy yesterday's breakfast").And.NotContain("Copy yesterday's dinner");
    }

    [Fact]
    public async Task Nothing_to_copy_is_a_neutral_note_not_a_success()
    {
        var (client, _) = await app.SignedInClientAsync();
        var token = await AppFactory.TokenAsync(client, "/food");
        var request = new HttpRequestMessage(HttpMethod.Post, "/food/copy")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["date"] = Today.ToString("yyyy-MM-dd"), ["meal"] = "Dinner", ["__RequestVerificationToken"] = token, ["requestId"] = Guid.NewGuid().ToString() }),
        };
        var response = await client.SendAsync(request);
        var page = await client.GetStringAsync(response.Headers.Location!.OriginalString);
        page.Should().Contain("banner is-info").And.NotContain("banner is-success");
    }

    [Fact]
    public async Task Any_day_s_meal_is_copied_from_the_sheet()
    {
        var (client, userId) = await app.SignedInUserAsync();
        await using var s = new UserScope(fixture, userId);
        await s.FoodLog.AddQuickAsync(Today.AddDays(-4), Meal.Dinner, "Stew", 640, 30, 50, 15, null, null, default);
        var (today, from) = (Today.ToString("yyyy-MM-dd"), Today.AddDays(-4).ToString("yyyy-MM-dd"));

        (await client.GetStringAsync("/food")).Should().Contain($"/food/copy?date={today}&amp;meal=Lunch");
        (await client.GetStringAsync($"/food/copy?date={today}&meal=Lunch")).Should().NotContain("Stew");
        var sheet = await client.GetStringAsync($"/food/copy?date={today}&meal=Lunch&from={from}");
        sheet.Should().Contain("Stew").And.Contain("name=\"fromMeal\" value=\"Dinner\"");

        var response = await client.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/food/copy")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["date"] = today, ["meal"] = "Lunch", ["from"] = from, ["fromMeal"] = "Dinner",
                ["__RequestVerificationToken"] = await AppFactory.TokenAsync(client, "/food"), ["requestId"] = Guid.NewGuid().ToString(),
            }),
        });

        response.StatusCode.Should().Be(System.Net.HttpStatusCode.Redirect);
        (await s.FoodLog.DayAsync(Today, default)).For(Meal.Lunch).Should().ContainSingle(e => e.Description == "Stew" && e.Kcal == 640);
    }

    [Fact]
    public async Task A_wrong_barcode_keeps_the_digits_and_says_why_next_to_them()
    {
        var (client, _) = await app.SignedInClientAsync();
        var html = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/food/barcode?date=2026-09-28&meal=Lunch&code=12345678"));
        html.Should().Contain("value=\"12345678\"").And.Contain("class=\"field-error\"").And.Contain("isn't a valid EAN or UPC barcode");
        html.Should().Contain("placeholder=\"8–13 digits\"");
    }

    [Fact]
    public async Task Weekly_sets_name_the_dates_not_the_week_number()
    {
        var (client, userId) = await app.SignedInUserAsync();
        await using var s = new UserScope(fixture, userId);
        var template = await s.Templates.CreateAsync("Upper", default);
        await s.Templates.AddExerciseAsync(template.Id, (await s.Db.Exercises.FirstAsync(e => e.Name == "Bench press")).Id, default);
        var session = await s.Sessions.GetAsync((await s.Sessions.StartAsync(template.Id, default)).Id, default);
        await s.Sessions.LogSetAsync(new Plate.Web.Features.Training.LogSetInput(Guid.NewGuid(), session.Exercises[0].Id, 60, 10, null, false, null), default);

        var html = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/progress"));
        html.Should().MatchRegex(@"\d{1,2} \w+–\d{1,2} \w+");
    }

    [Fact]
    public async Task Progress_chart_uses_the_saved_minimum_for_yesterday()
    {
        var (client, userId) = await app.SignedInUserAsync();
        await using var system = fixture.CreateContext(null);
        await system.Profiles.IgnoreQueryFilters().Where(p => p.UserId == userId).ExecuteUpdateAsync(p => p
            .SetProperty(x => x.Sex, Sex.Male).SetProperty(x => x.BirthYear, 1990).SetProperty(x => x.HeightCm, 180));
        await using (var seed = new UserScope(fixture, userId))
        {
            await seed.Bodyweights.SetAsync(Today, 80, default);
        }

        await client.GetStringAsync("/progress");
        await using (var db = fixture.CreateContext(userId))
        {
            var now = await db.NutritionTargetDays.SingleAsync();
            var yesterday = now.Date.AddDays(-1);
            var values = System.Text.Json.Nodes.JsonNode.Parse(now.Values)!;
            values["macros"]!["proteinMinG"] = 95;
            db.NutritionTargetDays.Add(new() { UserId = userId, Date = yesterday, Values = values.ToJsonString() });
            db.FoodLog.Add(new() { UserId = userId, Date = yesterday, Description = "Stored day", Kcal = 200, CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }

        var html = await client.GetStringAsync("/progress");
        var json = System.Text.RegularExpressions.Regex.Match(html, "<script[^>]*id=\"protein-data\"[^>]*>(.*?)</script>", System.Text.RegularExpressions.RegexOptions.Singleline).Groups[1].Value;
        var minimum = System.Text.Json.Nodes.JsonNode.Parse(json)!["minimum"]!.AsArray();
        minimum[^2]!.GetValue<int>().Should().Be(95);
    }

    [Fact]
    public async Task Bulgarian_progress_keeps_the_custom_exercise_name()
    {
        var (client, userId) = await app.SignedInUserAsync();
        await using var system = fixture.CreateContext(null);
        await system.Profiles.IgnoreQueryFilters().Where(p => p.UserId == userId).ExecuteUpdateAsync(p => p
            .SetProperty(x => x.Language, Language.Bulgarian));
        await using var s = new UserScope(fixture, userId);
        var custom = await s.Exercises.CreateAsync("Warm-up", Muscle.Chest, Equipment.Other, [], false, default);
        var session = await s.Sessions.StartAsync(null, default);
        var item = await s.Sessions.AddExerciseAsync(session.Id, custom.Id, default);
        await s.Sessions.LogSetAsync(new(Guid.NewGuid(), item, 20, 10, null, false, null), default);
        await s.Sessions.FinishAsync(session.Id, default);

        var html = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/progress"));
        html.Should().MatchRegex(@"<option value=""\d+"" selected=""selected"">Warm-up</option>");
    }
}
