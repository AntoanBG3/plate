using System.Net;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Web.Data;
using Plate.Web.Features.Admin;
using Plate.Web.Features.Feedback;
using Plate.Web.Features.Food;
using Plate.Web.Integrations;

namespace Plate.Web.Tests;

/// <summary>The admin area's AI and System: what the models cost and how they did, the app's use, and the audit log by day (SPEC 12).</summary>
public class AdminAiAndSystemTests(AppFixture shared) : IClassFixture<AppFixture>
{
    private readonly AppFactory app = shared.App;
    private readonly PostgresFixture fixture = shared.Db;

    private static Task<string> PageAsync(HttpClient client, string path) => client.GetStringAsync(path);

    /// <summary>The page's words without its tags, each run of spaces as one.</summary>
    private static string Words(string html) => Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]+>", " ")), "[ \r\n]+", " ");

    /// <summary>The rows of the page's tables, their cells joined by " | ".</summary>
    private static List<string> Rows(string page) =>
        [.. Regex.Matches(page, "<tr>\\s*<th scope=\"row\">.*?</tr>", RegexOptions.Singleline)
            .Select(r => string.Join(" | ", Regex.Matches(r.Value, "<t[hd][^>]*>(.*?)</t[hd]>", RegexOptions.Singleline).Select(c => Words(c.Groups[1].Value).Trim())))];

    private static async Task<DateTimeOffset> LocalNowAsync(IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        return TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById(UserProfile.DefaultTimeZoneId));
    }

    [Fact]
    public async Task Spending_is_this_month_against_last_month_by_task_and_by_model()
    {
        var now = await LocalNowAsync(app.Services);
        // Noon on the first of last month: counted by any day of this one.
        var before = new DateTimeOffset(now.Year, now.Month, 1, 12, 0, 0, TimeSpan.Zero).AddMonths(-1);
        var user = await fixture.CreateUserAsync();
        await using (var db = fixture.CreateContext(null))
        {
            await db.AiCalls.IgnoreQueryFilters().ExecuteDeleteAsync();
            db.AiCalls.AddRange(
                new AiCall { UserId = user, At = DateTimeOffset.UtcNow, Task = "parser", Model = "meta/muse-ember", Cost = 1.5m },
                new AiCall { UserId = user, At = DateTimeOffset.UtcNow, Task = "matcher", Model = "google/gemini-decision-2-20261215", Cost = 0.004m },
                new AiCall { UserId = user, At = DateTimeOffset.UtcNow, Task = "matcher", Model = "google/gemini-decision-2", Failed = true },
                new AiCall { UserId = user, At = DateTimeOffset.UtcNow, Task = "namer", Model = "meta/muse-ember", Cost = 0.25m },
                new AiCall { UserId = user, At = before, Task = "weekly", Model = "openai/gpt-6-luna", Cost = 0.75m },
                new AiCall { UserId = user, At = before.AddMonths(-1), Task = "weekly", Model = "openai/gpt-6-luna", Cost = 9m });
            await db.SaveChangesAsync();
        }

        var admin = await AdminTests.UnlockedDevAsync(app);
        Words(await PageAsync(admin, "/admin/ai")).Should().Contain($"$1.75 in {now:MMMM} $0.75 by this day in {now.AddMonths(-1):MMMM}, $0.75 in all");

        var page = await PageAsync(admin, "/admin/ai/spending");
        Rows(page).Should().Equal(
            "Food parser | 1 | $1.50 | $0", "Food names | 1 | $0.25 | $0", "Food matcher 1 failed | 2 | <$0.01 | $0", "Weekly summary | 0 | $0 | $0.75", "All | 4 | $1.75 | $0.75",
            "meta/muse-ember | 2 | $1.75 | $0", "google/gemini-decision-2 1 failed | 2 | <$0.01 | $0", "openai/gpt-6-luna | 0 | $0 | $0.75", "All | 4 | $1.75 | $0.75");
        page.Should().NotContain("Recorded since", "the first call is from before last month");
    }

    [Fact]
    public async Task The_matchers_corrections_are_found_under_the_model_whose_dated_version_answered()
    {
        var user = await fixture.CreateUserAsync();
        await using (var db = fixture.CreateContext(null))
        {
            await db.ParseRuns.IgnoreQueryFilters().ExecuteDeleteAsync();
            db.ParseRuns.AddRange(Enumerable.Range(0, ModelAccuracy.MinRuns).Select(i => new ParseRun
            {
                UserId = user, CreatedAt = DateTimeOffset.UtcNow, ConfirmedAt = DateTimeOffset.UtcNow, Text = "an apple", Parsed = "[]", Resolved = "[]", AiModel = "some/other",
                MatchModel = AiTasks.DefaultModel(AiTask.Matcher) + "-20261215", Corrections = i < 5 ? ParseCorrection.MatchChanged : ParseCorrection.None,
            }));
            await db.SaveChangesAsync();
        }

        await using (var scope = app.Services.CreateAsyncScope())
        {
            var stats = (await scope.ServiceProvider.GetRequiredService<ModelAccuracyReport>().ForAsync(AiTask.Matcher, default))[AiTasks.DefaultModel(AiTask.Matcher)];
            (stats.Enough, stats.CorrectionRate, stats.DownRate).Should().Be((true, 0.25m, 0m));
        }

        var page = Words(await PageAsync(await AdminTests.UnlockedDevAsync(app), "/admin/ai"));
        page.Should().Contain($"Food parser {OpenRouterOptions.DefaultModel} $", "another model's corrections don't count for the one in use");
    }

    [Fact]
    public async Task A_model_page_compares_what_was_corrected_before_and_after_a_change()
    {
        var user = await fixture.CreateUserAsync();
        var changed = DateTimeOffset.UtcNow.AddDays(-5);
        IEnumerable<ParseRun> Runs(int count, int corrected, DateTimeOffset at, bool photo = false, bool confirmed = true, string? error = null) => Enumerable.Range(0, count).Select(i => new ParseRun
        {
            UserId = user, CreatedAt = at, ConfirmedAt = confirmed ? at : null, Text = "an apple", Parsed = "[]", Resolved = "[]", AiModel = "some/other", FromPhoto = photo, ParserError = error,
            Corrections = i < corrected ? ParseCorrection.GramsChanged : ParseCorrection.None,
        });
        IEnumerable<ParseRun> AnsweredBefore(int count, DateTimeOffset at)
        {
            Per100g raw = new(120, 22, 0, 3), cooked = new(165, 31, 0, 4);
            const ParseCorrection stored = ParseCorrection.MatchChanged | ParseCorrection.ValuesEdited;
            foreach (var run in Runs(count, 0, at))
            {
                run.Corrections = stored;
                run.Resolved = FeedbackJson.Write<IReadOnlyList<ResolvedRow>>([new("chicken", 100, raw, 1, "Chicken, raw", Confidence.High, [], null, null) { Choice = new StateChoice(FoodState.Raw, new ChoiceFood(2, "Chicken, cooked", cooked, FoodState.Cooked)) }]);
                run.Saved = FeedbackJson.Write<IReadOnlyList<SavedRow>>([new(true, "chicken", 100, cooked, 2, stored)]);
                yield return run;
            }
        }

        AdminAudit Change(string action, string task, string detail, DateTimeOffset at) => new() { At = at, Via = AdminVia.Web, Action = action, Target = task, Detail = detail };
        await using (var db = fixture.CreateContext(null))
        {
            await db.ParseRuns.IgnoreQueryFilters().ExecuteDeleteAsync();
            await db.LabelScans.IgnoreQueryFilters().ExecuteDeleteAsync();
            await db.AdminAudit.Where(a => a.Action == AuditActions.ModelSet || a.Action == AuditActions.EffortSet).ExecuteDeleteAsync();
            db.ParseRuns.AddRange([
                .. Runs(20, 10, changed.AddDays(-1)), .. Runs(22, 5, changed.AddDays(1)),
                // One saved without a food it left out, and older ones where cooked or raw was only answered.
                .. Runs(1, 0, changed.AddDays(1), error: "Skipped 1 item with impossible amounts or values."), .. AnsweredBefore(2, changed.AddDays(1)),
                // None of these are typed meals that were saved.
                .. Runs(9, 9, changed.AddDays(3), photo: true), .. Runs(3, 0, changed.AddDays(1), confirmed: false), .. Runs(2, 0, changed.AddDays(1), confirmed: false, error: "Timeout")]);
            db.AdminAudit.AddRange(
                Change(AuditActions.ModelSet, "parser", "meta/muse-ember -> openai/gpt-6-luna", changed),
                Change(AuditActions.EffortSet, "parser", "lowest -> high", changed.AddMinutes(1)),
                Change(AuditActions.ModelSet, "matcher", "off -> google/gemini-decision-2", changed.AddDays(2)),
                Change(AuditActions.ModelSet, "parser", "a/long-gone -> meta/muse-ember", changed.AddDays(-100)));
            await db.SaveChangesAsync();
        }

        await using (var scope = app.Services.CreateAsyncScope())
        {
            var report = scope.ServiceProvider.GetRequiredService<ModelAccuracyReport>();
            var change = (await report.ChangesAsync(AiTask.Parser, default)).Should().ContainSingle().Subject;
            (change.Before.Saved, change.Before.Corrected, change.After.Saved, change.After.Corrected).Should().Be((20, 10, 25, 5));
            change.Others.Should().Equal("Food matcher");
            var photos = (await report.ChangesAsync(AiTask.Matcher, default)).Should().ContainSingle().Subject;
            (photos.Before.Saved, photos.After.Saved).Should().Be((45, 9), "the matcher works on typed meals and on photos");
            (await report.ChangesAsync(AiTask.Weekly, default)).Should().BeEmpty();
        }

        using var listed = new AppFactory(fixture, settings: new Dictionary<string, string?> { ["DailyTotals:Enabled"] = "false" }, services: s => s.AddHttpClient<OpenRouterModels>().ConfigurePrimaryHttpMessageHandler(() => new StubOpenRouter()));
        var admin = await AdminTests.UnlockedDevAsync(listed);
        Words(await PageAsync(admin, "/admin/ai/model/parser")).Should().Contain("Before and after 50% to 20%")
            .And.Contain("muse-ember to gpt-6-luna, effort lowest to high").And.Contain("Before 50% of 20 corrected After 20% of 25 corrected").And.Contain("Changed in this time too: food matcher");
        Words(await PageAsync(admin, "/admin/ai/model/matcher")).Should().Contain("off to gemini-decision-2").And.Contain("9 of 9 corrected, too few to say");
        (await PageAsync(admin, "/admin/ai/model/label")).Should().NotContain("Before and after", "nothing changed there");
    }

    [Fact]
    public async Task The_key_has_a_page_of_its_own_that_its_forms_come_back_to()
    {
        var admin = await AdminTests.UnlockedDevAsync(app);
        (await PageAsync(admin, "/admin/ai")).Should().Contain("href=\"/admin/ai/key\"").And.NotContain("name=\"apiKey\"");
        (await PageAsync(admin, "/admin/ai/key")).Should().Contain("name=\"apiKey\"").And.Contain("No key").And.NotContain("Remove key").And.NotContain("Test key");

        try
        {
            var token = await AppFactory.TokenAsync(admin, "/admin/ai/key");
            AppFactory.IsRedirectTo(await AppFactory.PostAsync(admin, "/admin/ai/key/test", token, []), "/admin/ai/key").Should().BeTrue();
            await using (var scope = app.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<OpenRouterSettings>().SetKeyAsync("sk-or-v1-made-up-0123456789wxyz", default);
            }

            (await PageAsync(admin, "/admin/ai/key")).Should().Contain("ends in wxyz").And.Contain("Test key").And.NotContain("0123456789wxyz");
            (await PageAsync(admin, "/admin/ai")).Should().Contain("ends in wxyz");
            AppFactory.IsRedirectTo(await AppFactory.PostAsync(admin, "/admin/ai/key/remove", token, []), "/admin/ai/key").Should().BeTrue();
            (await PageAsync(admin, "/admin/ai/key")).Should().Contain("No key");
        }
        finally
        {
            await using var db = fixture.CreateContext(null);
            await db.AppSettings.Where(s => s.Name == OpenRouterSettings.KeySettingName).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task System_counts_people_meals_and_workouts_and_the_open_errors()
    {
        var today = DateOnly.FromDateTime((await LocalNowAsync(app.Services)).DateTime);
        var now = DateTimeOffset.UtcNow;
        var (eater, lifter, scale) = (await fixture.CreateUserAsync(), await fixture.CreateUserAsync(), await fixture.CreateUserAsync());
        FoodLogEntry Food(DateOnly day, Meal meal, bool deleted = false) =>
            new() { UserId = eater, Date = day, Meal = meal, CreatedAt = now, Description = "Secret soup", Grams = 1, DeletedAt = deleted ? now : null };
        WorkoutSession Workout(DateTimeOffset at, params DateTimeOffset?[] sets) => new()
        {
            UserId = lifter, StartedAt = at, EndedAt = at,
            Exercises = [new SessionExercise { Exercise = new Exercise { Name = $"Row {Guid.NewGuid():N}" }, Sets = [.. sets.Select((deleted, i) => new SetEntry { ClientId = Guid.NewGuid(), SetNumber = i + 1, Reps = 5, WeightKg = 1, CompletedAt = at, DeletedAt = deleted })] }],
        };
        await using (var db = fixture.CreateContext(null))
        {
            db.FoodLog.AddRange(Food(today, Meal.Lunch), Food(today, Meal.Lunch), Food(today, Meal.Dinner), Food(today, Meal.Snack, deleted: true), Food(today.AddDays(-7), Meal.Lunch));
            db.Sessions.AddRange(Workout(now, null, null), Workout(now), Workout(now, now));
            db.Bodyweights.Add(new BodyweightEntry { UserId = scale, Date = today, WeightKg = 80 });
            db.ErrorEvents.AddRange(
                new ErrorEvent { Fingerprint = "open", Type = "TypeError", FirstSeenAt = now, LastSeenAt = now.AddDays(-20), Count = 1 },
                new ErrorEvent { Fingerprint = "done", Type = "TypeError", FirstSeenAt = now, LastSeenAt = now, Count = 1, DealtWithAt = now });
            var day = DateOnly.FromDateTime(now.UtcDateTime);
            db.DailyTotals.AddRange(
                new DailyTotal { Day = day, Kind = TotalKind.Feature, Name = "food.barcode", Count = 3 },
                new DailyTotal { Day = day.AddDays(-27), Kind = TotalKind.Feature, Name = "food.barcode", Count = 4 },
                new DailyTotal { Day = day.AddDays(-28), Kind = TotalKind.Feature, Name = "food.barcode", Count = 100 },
                new DailyTotal { Day = day.AddDays(-1), Kind = TotalKind.External, Name = "openfoodfacts", Count = 4, Failures = 1, DurationMs = 6000 });
            await db.SaveChangesAsync();
        }

        var admin = await AdminTests.UnlockedDevAsync(app);
        var system = Words(await PageAsync(admin, "/admin/system"));
        system.Should().Contain("3 people 2 meals 1 workout").And.Contain("Errors 1 open").And.Contain("Outside services 1 of 4 failed").And.Contain("Lock now").And.MatchRegex(@"Version running since \d+ \w+ \d{4}, \d\d:\d\d");

        var page = await PageAsync(admin, "/admin/usage");
        page.Should().NotContain("Secret");
        Rows(page).Should().HaveCount(UsageAdmin.Weeks);
        Rows(page)[..3].Should().Equal(
            $"{AdminWords.Days(today.AddDays(-6), today)} | 3 | 2 | 1", $"{AdminWords.Days(today.AddDays(-13), today.AddDays(-7))} | 1 | 1 | 0", $"{AdminWords.Days(today.AddDays(-20), today.AddDays(-14))} | 0 | 0 | 0");
        Words(page).Should().Contain("Barcode 7 ", "the 28 days that end today");
        Words(await PageAsync(admin, "/admin/services")).Should().Contain("Open Food Facts 1 failed, 1.5\u00a0s on average 4").And.NotContain("DAILY_TOTALS");

        await using var off = new AppFactory(fixture, settings: new Dictionary<string, string?> { ["DailyTotals:Enabled"] = "false" });
        var uncounted = await AdminTests.UnlockedDevAsync(off);
        Words(await PageAsync(uncounted, "/admin/system")).Should().Contain("Outside services not counted");
        Words(await PageAsync(uncounted, "/admin/services")).Should().Contain("Counting is turned off (DAILY_TOTALS), so what follows is from before that.");
    }

    [Fact]
    public async Task The_audit_log_is_grouped_by_the_days_of_the_accounts_own_zone()
    {
        var (admin, email, passkey) = await AdminTests.DevAsync(app);
        (await AdminTests.UnlockAsync(admin, passkey)).EnsureSuccessStatusCode();
        await using (var db = fixture.CreateContext(null))
        {
            var id = await db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync();
            await db.Profiles.IgnoreQueryFilters().Where(p => p.UserId == id).ExecuteUpdateAsync(p => p.SetProperty(x => x.TimeZoneId, "Asia/Tokyo"));
            db.AdminAudit.AddRange(
                new AdminAudit { At = new(2025, 3, 4, 14, 0, 0, TimeSpan.Zero), UserId = id, Via = AdminVia.Web, Action = AuditActions.Lock },
                new AdminAudit { At = new(2025, 3, 4, 16, 0, 0, TimeSpan.Zero), Via = AdminVia.Cli, Action = AuditActions.ModelSet, Target = "parser", Detail = "a -> b" });
            await db.SaveChangesAsync();
        }

        var changes = Words(await PageAsync(admin, "/admin/audit"));
        changes.Should().Contain("5 Mar 2025 Food parser: another model 01:00 · a to b · over SSH").And.NotContain("4 Mar 2025", "a lock changes nothing");
        var page = Words(await PageAsync(admin, "/admin/audit?all=true"));
        page.Should().Contain("5 Mar 2025 Food parser: another model 01:00 · a to b · over SSH 4 Mar 2025 Locked 23:00", "16:00 in UTC is the next day in Tokyo");
        page.Should().Contain("Today").And.NotContain($"· {email}", "only others are named");
    }

    [Fact]
    public void A_tried_meal_says_what_differs_from_what_was_saved()
    {
        EvalFresh rye = new("Bread", 60, 3, "Bread, rye"), white = new("Bread", 30, 2, "Bread, white"), jam = new("Jam", 20, null, null);
        var same = new EvalCaseResult(1, "bread", new AgreementResult(1, 1, 1, 0), 0, null, [rye], [rye]);
        EvalDetails.Outcome(same).Should().Be("The same as saved");

        var other = new EvalCaseResult(2, "bread", new AgreementResult(1, 0, 0, 1), 0, null, [white, jam], [rye], new MealNutrients(150, 5, 28, 2), new MealNutrients(139.6m, 3, 28, 1));
        EvalDetails.Agrees(other).Should().BeFalse();
        EvalDetails.Outcome(other).Should().Be("0 of 1 food, 0 of 1 amount, 1 too many, 140 kcal instead of 150");
        EvalDetails.Foods(other.Fresh).Should().Be("Bread, 30 g (Bread, white)\nJam, 20 g (AI estimate)");
        EvalDetails.Outcome(same with { Score = same.Score with { LoggedLater = 1 }, Fresh = [rye, jam] }).Should().Be("The same as saved, and 1 more that was logged afterwards");
        EvalDetails.Outcome(other with { Score = other.Score with { LoggedLater = 2 } }).Should().Be("0 of 1 food, 0 of 1 amount, 1 too many, 2 more that were logged afterwards, 140 kcal instead of 150");
        EvalDetails.Outcome(other with { Error = "No answer. Enter the food by hand." }).Should().Be("No answer.");
    }

    [Theory]
    [InlineData("invite-create", "5", "Ivan from the gym", "Invite made: Ivan from the gym", null)]
    [InlineData("reset-link-revoke", "a@b.bg", "2", "Reset link revoked: a@b.bg", null)]
    [InlineData("status", "feedback #2", "NeedsInfo, reply", "Report #2", "Needs info, reply")]
    [InlineData("status", "error #3", "Dealt with", "Error #3", "Dealt with")]
    [InlineData("effort-set", "label", "lowest -> low", "Label reader: another effort", "lowest to low")]
    [InlineData("something-new", "x", null, "Something new: x", null)]
    public void An_audit_entry_is_in_words(string action, string target, string? detail, string what, string? more) =>
        AdminWords.OfAudit(new AdminAudit { Action = action, Target = target, Detail = detail }).Should().Be((what, more));

    [Theory]
    [InlineData("2026-12-24", "2026-12-30", "24 to 30 Dec")]
    [InlineData("2026-12-28", "2027-01-03", "28 Dec to 3 Jan")]
    public void Days_name_the_month_once_when_it_is_the_same(string from, string to, string text) =>
        AdminWords.Days(DateOnly.Parse(from), DateOnly.Parse(to)).Should().Be(text);
}
