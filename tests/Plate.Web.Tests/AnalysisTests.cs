using System.Net;
using System.Text.RegularExpressions;
using FluentAssertions;
using Plate.Core.Analysis;
using Plate.Core.Analytics;
using Plate.Core.Domain;
using Plate.Core.Time;
using Plate.Core.Training;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Tests;

/// <summary>The Analysis page (SPEC 5.13). The formulas have their own tests in Plate.Core.Tests.</summary>
public class AnalysisTests(AppFixture host) : IClassFixture<AppFixture>
{
    private readonly PostgresFixture fixture = host.Db;
    private readonly AppFactory app = host.App;

    private static DateOnly Today => UserClock.Today(DateTimeOffset.UtcNow, UserProfile.DefaultTimeZoneId);

    /// <summary>A man of 180 cm and 25 years on a cut to 78 kg, weighed on each of the last 15 days: from 82.4 to 81, 0.1 kg less a day.</summary>
    private async Task<UserScope> CuttingAsync(string userId)
    {
        var s = new UserScope(fixture, userId);
        var profile = await s.Db.Profiles.SingleAsync();
        profile.Sex = Sex.Male;
        profile.HeightCm = 180;
        profile.BirthYear = Today.Year - 25;
        profile.Goal = Goal.Cut;
        profile.TargetRatePercentPerWeek = 0.5m;
        profile.GoalWeightKg = 78;
        profile.CutStartedOn = Today.AddDays(-28);
        for (var day = 0; day <= 14; day++)
        {
            s.Db.Bodyweights.Add(new BodyweightEntry { UserId = userId, Date = Today.AddDays(day - 14), WeightKg = 82.4m - 0.1m * day });
        }

        await s.Db.SaveChangesAsync();
        return s;
    }

    private static string Section(string html, string marker) =>
        html[html.IndexOf(marker, StringComparison.Ordinal)..][..500];

    [Fact]
    public async Task It_shows_the_figures_and_the_forecast_from_the_persons_own_data()
    {
        var (client, userId) = await app.SignedInUserAsync();
        await using var s = await CuttingAsync(userId);

        var html = WebUtility.HtmlDecode(await client.GetStringAsync("/progress/analysis"));

        // 81 / 1.8² = 25.0; 10 · 81 + 6.25 · 180 − 5 · 25 + 5 = 1815.
        Section(html, "data-bmi").Should().Contain("Overweight").And.Contain(">25<");
        Section(html, "data-normal-weight").Should().Contain("59.9–80.7 kg");
        Section(html, "data-basal").Should().Contain("1815 kcal");
        Section(html, "data-need").Should().Contain("From your profile");
        // 3 kg at 0.1 kg a day are 30 days.
        html.Should().Contain($">{Plate.Web.Features.Ui.DayMonthLong(Today.AddDays(30), Today.Year)}<").And.Contain("−0.7 kg a week").And.Contain("explains 100%");
        // 0.7 kg of 81 is 0.86% a week, over one and a half times the planned 0.5% but under 1%, so the pace is right.
        html.Should().Contain("data-recommendation=\"LogMoreDays\"").And.Contain("data-recommendation=\"TrainMoreOften\"").And.Contain("data-recommendation=\"OnTrack\"");
    }

    [Fact]
    public async Task Until_the_estimate_adapts_both_pages_say_what_is_still_missing()
    {
        var (client, userId) = await app.SignedInUserAsync();
        await using var s = await CuttingAsync(userId);

        // 14 days before today, all weighed and none with food: ten of them need it.
        foreach (var page in (string[])["/today", "/progress/analysis"])
        {
            (await client.GetStringAsync(page)).Should().Contain("To fit your calories to you, the app still needs: food logged on 10 more days.");
        }

        for (var day = 1; day <= 10; day++)
        {
            s.Db.FoodLog.Add(new FoodLogEntry { UserId = userId, Date = Today.AddDays(-day), Meal = Meal.Lunch, Description = "Lunch", Grams = 500, Kcal = 2200, ProteinG = 90, CarbsG = 200, FatG = 80 });
        }

        await s.Db.SaveChangesAsync();
        (await client.GetStringAsync("/today")).Should().NotContain("data-adaptive-missing").And.Contain("adaptive from 14 days of data");
        Section(await client.GetStringAsync("/progress/analysis"), "data-need").Should().Contain("From your weigh-ins and food").And.NotContain("data-adaptive-missing");
    }

    [Fact]
    public async Task Workouts_and_logged_days_of_the_last_weeks_answer_the_recommendations_about_them()
    {
        var (client, userId) = await app.SignedInUserAsync();
        await using var s = await CuttingAsync(userId);
        for (var i = 1; i <= 8; i++)
        {
            var start = DateTimeOffset.UtcNow.AddDays(-3 * i);
            s.Db.Sessions.Add(new WorkoutSession { UserId = userId, StartedAt = start, EndedAt = start.AddHours(1) });
        }

        for (var day = 1; day <= 5; day++)
        {
            s.Db.FoodLog.Add(new FoodLogEntry { UserId = userId, Date = Today.AddDays(-day), Meal = Meal.Lunch, Description = "Dinner", Grams = 500, Kcal = 2200, ProteinG = 90, CarbsG = 200, FatG = 80 });
        }

        await s.Db.SaveChangesAsync();

        var html = await client.GetStringAsync("/progress/analysis");

        html.Should().NotContain("LogMoreDays").And.NotContain("TrainMoreOften");
        html.Should().Contain("data-recommendation=\"ProteinLow\"").And.Contain("You average 90 g");
    }

    [Fact]
    public async Task Today_shows_the_most_important_recommendation_and_Progress_the_first_three()
    {
        var (client, userId) = await app.SignedInUserAsync();
        await using var s = await CuttingAsync(userId);
        async Task<string[]> KindsAsync(string path, string attribute) => Regex.Matches(await client.GetStringAsync(path), $" {attribute}=\"(\\w+)\"").Select(m => m.Groups[1].Value).ToArray();

        // The same as in the analysis: too few logged days, a pace that is right, and too few workouts.
        string[] all = ["LogMoreDays", "OnTrack", "TrainMoreOften"];
        (await KindsAsync("/progress/analysis", "data-recommendation")).Should().Equal(all);
        (await KindsAsync("/progress", "data-recommendation")).Should().Equal(all);
        (await KindsAsync("/today", "data-advice")).Should().Equal("LogMoreDays");
        (await client.GetStringAsync("/progress")).Should().NotContain("data-all-recommendations");

        // Obese while bulking, with nothing logged: four, so the last is only in the analysis.
        var profile = await s.Db.Profiles.SingleAsync();
        (profile.Goal, profile.HeightCm) = (Goal.Bulk, 160);
        await s.Db.Bodyweights.Where(w => w.Date > Today.AddDays(-10)).ExecuteDeleteAsync();
        await s.Db.SaveChangesAsync();
        all = ["ObesityOnBulk", "WeighMoreOften", "LogMoreDays", "TrainMoreOften"];
        (await KindsAsync("/progress/analysis", "data-recommendation")).Should().Equal(all);
        (await KindsAsync("/progress", "data-recommendation")).Should().Equal(all[..3]);
        (await client.GetStringAsync("/progress")).Should().Contain("data-all-recommendations");
        (await KindsAsync("/today", "data-advice")).Should().Equal("ObesityOnBulk");
    }

    [Fact]
    public async Task After_a_goal_change_the_new_goal_is_not_judged_by_the_weeks_of_the_old_one()
    {
        var (client, userId) = await app.SignedInUserAsync();
        await using (var s = await CuttingAsync(userId)) { }
        async Task<string> ChangeAsync(string goal, string rate)
        {
            await AppFactory.PostAsync(client, "/settings/goal", await AppFactory.TokenAsync(client, "/settings/goal"), new() { ["goal"] = goal, ["targetRatePercentPerWeek"] = rate });
            return await client.GetStringAsync("/progress/analysis");
        }

        // The last weeks lose 0.86% a week, which was the plan until today.
        (await ChangeAsync("Maintain", "0")).Should().NotContain("NotSteady");
        (await ChangeAsync("Bulk", "0.25")).Should().NotContain("GainingTooSlowly");
        await using var later = new UserScope(fixture, userId);
        (await later.Db.Profiles.SingleAsync()).GoalChangedOn.Should().Be(Today);
        (await later.Db.Profiles.SingleAsync()).GoalChangedOn = Today.AddDays(-28);
        await later.Db.SaveChangesAsync();
        (await client.GetStringAsync("/progress/analysis")).Should().Contain("data-recommendation=\"GainingTooSlowly\"");
    }

    [Fact]
    public async Task Enough_weigh_ins_over_too_few_days_need_only_time()
    {
        var (client, userId) = await app.SignedInUserAsync();
        await using var s = await CuttingAsync(userId);
        // Eight, the first 13 days ago.
        int[] kept = [13, 12, 9, 7, 5, 3, 1, 0];
        var dates = kept.Select(d => Today.AddDays(-d)).ToList();
        await s.Db.Bodyweights.Where(w => !dates.Contains(w.Date)).ExecuteDeleteAsync();

        (await client.GetStringAsync("/today")).Should().NotContain("WeighMoreOften");
        var html = WebUtility.HtmlDecode(await client.GetStringAsync("/progress/analysis"));

        html.Should().NotContain("WeighMoreOften").And.Contain("Days between the first and the last one: 13. The forecast needs at least 14.");
    }

    [Fact]
    public async Task Without_a_weigh_in_for_over_a_week_the_forecast_and_the_advice_agree()
    {
        var (client, userId) = await app.SignedInUserAsync();
        await using var s = await CuttingAsync(userId);
        // Fifteen weigh-ins, the last of them 10 days ago.
        foreach (var w in await s.Db.Bodyweights.OrderBy(w => w.Date).ToListAsync())
        {
            await s.Db.Bodyweights.Where(b => b.Id == w.Id).ExecuteUpdateAsync(u => u.SetProperty(b => b.Date, w.Date.AddDays(-10)));
        }

        var html = WebUtility.HtmlDecode(await client.GetStringAsync("/progress/analysis"));

        html.Should().Contain("No weigh-in for over a week").And.NotContain("data-forecast-date").And.Contain("Days since your last weigh-in: 10.");
    }

    [Fact]
    public async Task Food_a_goal_weight_and_a_muscle_out_of_range_are_named_with_the_persons_figures()
    {
        var (client, userId) = await app.SignedInUserAsync();
        await using var s = await CuttingAsync(userId);
        (await s.Db.Profiles.SingleAsync()).GoalWeightKg = 55;
        for (var day = 1; day <= 5; day++)
        {
            s.Db.FoodLog.Add(new FoodLogEntry { UserId = userId, Date = Today.AddDays(-day), Meal = Meal.Lunch, Description = "Lunch", Grams = 500, Kcal = 2300, ProteinG = 150, CarbsG = 370, FatG = 25, FiberG = 12, SaturatedFatG = 31 });
        }

        // Only the bench, twice a week, with a warm-up that doesn't count.
        var bench = await s.Db.Exercises.SingleAsync(e => e.Name == "Bench press");
        for (var i = 0; i < 8; i++)
        {
            var start = DateTimeOffset.UtcNow.AddDays(-3 * i - 1);
            s.Db.Sessions.Add(new WorkoutSession
            {
                UserId = userId, StartedAt = start, EndedAt = start.AddHours(1),
                Exercises = [new SessionExercise { ExerciseId = bench.Id, RepMin = 8, RepMax = 12, WorkingSets = 3, WeightIncrementKg = 2.5m, Sets = Enumerable.Range(1, 4).Select(n => new SetEntry { SetNumber = n, WeightKg = 60, Reps = 8, IsWarmup = n == 1, CompletedAt = start, ClientId = Guid.NewGuid() }).ToList() }],
            });
        }

        await s.Db.SaveChangesAsync();

        var html = WebUtility.HtmlDecode(await client.GetStringAsync("/progress/analysis"));

        Regex.Matches(html, "data-recommendation=\"(\\w+)\"").Select(m => m.Groups[1].Value)
            .Should().Equal("GoalWeightTooLow", "MuscleNeglected", "FatLow", "FiberLow", "SaturatedFatHigh");
        html.Should().Contain("At 55 kg your BMI would be 17.").And.Contain("Back: do at least 4 sets a week.")
            .And.Contain("You average 12 g").And.Contain("You average 31 g");
        (await client.GetStringAsync("/today")).Should().Contain("data-advice=\"GoalWeightTooLow\"");
    }

    [Fact]
    public async Task The_apps_own_plans_train_every_large_muscle_enough()
    {
        var (_, userId) = await app.SignedInUserAsync();
        await using var s = new UserScope(fixture, userId);
        var exercises = await s.Db.Exercises.Where(e => e.OwnerUserId == null).ToDictionaryAsync(e => e.Name);

        foreach (var plan in StarterPlans.All)
        {
            // Two workouts a week, the fewest the analysis asks for, in the order of the plan.
            var sets = Enumerable.Range(0, 8).SelectMany(i => plan.Templates[i % plan.Templates.Count].Exercises
                .SelectMany(e => Enumerable.Repeat(new VolumeSet(Today.AddDays(-27 + 7 * (i / 2) + 3 * (i % 2)), exercises[e.ExerciseName].PrimaryMuscle, exercises[e.ExerciseName].SecondaryMuscles), e.WorkingSets)));

            var week = WeeklyVolume.PerWeek(sets, Today, Recommendations.Weeks)!;
            Recommendations.LargeMuscles.Should().OnlyContain(m => week.GetValueOrDefault(m) >= Recommendations.MinSetsPerWeek, plan.Id);
        }
    }

    [Fact]
    public async Task Without_data_it_says_what_to_enter()
    {
        var (client, _) = await app.SignedInUserAsync();

        var html = WebUtility.HtmlDecode(await client.GetStringAsync("/progress/analysis"));

        html.Should().Contain("Add your weight").And.Contain("Fill in sex, height and birth year").And.Contain("Set a goal weight");
        html.Should().Contain("data-recommendation=\"WeighMoreOften\"");
        (await client.GetStringAsync("/progress")).Should().Contain("href=\"/progress/analysis\"");
    }

    [Fact]
    public async Task Another_persons_weight_is_not_used()
    {
        await using var other = await CuttingAsync((await app.SignedInUserAsync()).UserId);
        var (client, _) = await app.SignedInUserAsync();

        (await client.GetStringAsync("/progress/analysis")).Should().NotContain("measured on").And.Contain("Add your weight");
    }

    [Fact]
    public async Task People_under_twenty_get_no_category()
    {
        var (client, userId) = await app.SignedInUserAsync();
        await using var s = await CuttingAsync(userId);
        (await s.Db.Profiles.SingleAsync()).BirthYear = Today.Year - 17;
        await s.Db.SaveChangesAsync();

        var html = await client.GetStringAsync("/progress/analysis");

        html.Should().Contain("for people of 20 and over").And.NotContain("Overweight").And.NotContain("data-normal-weight");
    }

    [Fact]
    public async Task A_wrong_tap_on_the_goal_page_that_is_taken_back_changes_nothing()
    {
        var (client, userId) = await app.SignedInUserAsync();
        await using (var s = await CuttingAsync(userId)) { }
        async Task ChangeAsync(string goal, string rate) =>
            await AppFactory.PostAsync(client, "/settings/goal", await AppFactory.TokenAsync(client, "/settings/goal"), new() { ["goal"] = goal, ["targetRatePercentPerWeek"] = rate, ["goalWeightKg"] = "78" });

        await ChangeAsync("Bulk", "0.25");
        await ChangeAsync("Cut", "0.5");

        await using var after = new UserScope(fixture, userId);
        var profile = await after.Db.Profiles.SingleAsync();
        (profile.GoalChangedOn, profile.CutStartedOn).Should().Be(((DateOnly?)null, (DateOnly?)Today.AddDays(-28)));
        (await client.GetStringAsync("/progress/analysis")).Should().Contain("data-recommendation=\"OnTrack\"");
    }

    [Fact]
    public async Task A_cut_whose_target_was_raised_to_the_minimum_is_told_to_choose_a_slower_rate()
    {
        var (client, userId) = await app.SignedInUserAsync();
        await using var s = new UserScope(fixture, userId);
        var profile = await s.Db.Profiles.SingleAsync();
        (profile.Sex, profile.HeightCm, profile.BirthYear) = (Sex.Female, 158, Today.Year - 60);
        (profile.Goal, profile.TargetRatePercentPerWeek, profile.InitialMaintenanceKcal, profile.CutStartedOn) = (Goal.Cut, 1m, 1450, Today.AddDays(-60));
        for (var day = 0; day <= 27; day++)
        {
            s.Db.Bodyweights.Add(new BodyweightEntry { UserId = userId, Date = Today.AddDays(-day), WeightKg = 60 + 0.02m * day });
        }

        await s.Db.SaveChangesAsync();

        var html = WebUtility.HtmlDecode(await client.GetStringAsync("/progress/analysis"));

        html.Should().Contain("data-recommendation=\"TargetRaised\"").And.Contain("With a daily need of 1450 kcal").And.NotContain("LosingTooSlowly");
    }

    [Fact]
    public async Task A_weigh_in_from_another_year_is_shown_with_its_year()
    {
        var (client, userId) = await app.SignedInUserAsync();
        await using var s = new UserScope(fixture, userId);
        var date = new DateOnly(Today.Year - 1, 1, 15);
        s.Db.Bodyweights.Add(new BodyweightEntry { UserId = userId, Date = date, WeightKg = 80 });
        (await s.Db.Profiles.SingleAsync()).HeightCm = 180;
        await s.Db.SaveChangesAsync();

        WebUtility.HtmlDecode(await client.GetStringAsync("/progress/analysis")).Should().MatchRegex($"measured on [^<]*{date.Year}");
    }
}
