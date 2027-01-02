using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FluentAssertions;
using Plate.Core.Analysis;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Core.Time;
using Plate.Web.Features.Analysis;
using Plate.Web.Features.Body;
using Plate.Web.Features.Food;
using Plate.Web.Features.Profile;
using Plate.Web.Features.Training;

namespace Plate.Web.Tests;

/// <summary>The report for a period (SPEC 5.14): which days take part, and what the page shows.</summary>
public class ReportTests(AppFixture host) : IClassFixture<AppFixture>
{
    private readonly PostgresFixture fixture = host.Db;
    private readonly AppFactory app = host.App;

    private static DateOnly Today => UserClock.Today(DateTimeOffset.UtcNow, UserProfile.DefaultTimeZoneId);

    private static ReportService Reports(UserScope s) =>
        new(s.Db, new ProfileService(s.Db, TimeProvider.System), s.Bodyweights, new BodyAnalytics(s.Db, s.Bodyweights));

    private static FoodLogEntry Eaten(string userId, DateOnly date, decimal kcal, decimal protein, decimal carbs, decimal fat) =>
        new() { UserId = userId, Date = date, Meal = Meal.Lunch, Description = "Food", Grams = 100, Kcal = kcal, ProteinG = protein, CarbsG = carbs, FatG = fat };

    private static WorkoutSession Workout(string userId, DateOnly date, int exerciseId, bool finished = true, params (decimal Kg, int Reps, bool WarmUp)[] sets)
    {
        var start = new DateTimeOffset(date.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero);
        return new WorkoutSession
        {
            UserId = userId, StartedAt = start, EndedAt = finished ? start.AddMinutes(60) : null,
            Exercises = [new SessionExercise
            {
                ExerciseId = exerciseId, RepMin = 8, RepMax = 12, WorkingSets = 3, RestSeconds = 90, WeightIncrementKg = 2.5m,
                Sets = sets.Select((x, i) => new SetEntry { ClientId = Guid.NewGuid(), SetNumber = i + 1, WeightKg = x.Kg, Reps = x.Reps, IsWarmup = x.WarmUp, CompletedAt = start.AddMinutes(i) }).ToList(),
            }],
        };
    }

    [Theory]
    [InlineData(600)]
    [InlineData(150)]
    public async Task A_marked_day_has_no_effect_on_report_averages(int partialKcal)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var day = Today.AddDays(-2);
        s.Db.FoodLog.AddRange(Eaten(s.UserId, day, partialKcal, 15, 10, 5), Eaten(s.UserId, day.AddDays(1), 2000, 100, 250, 65));
        await s.Db.SaveChangesAsync();
        var query = new ReportQuery(day, day.AddDays(1));
        var before = await Reports(s).GetAsync(query, default);
        before.Logged.Should().HaveCount(partialKcal >= 200 ? 2 : 1);
        await s.FoodLog.SaveDayAsync(day, "Lunch out", true, default);
        var report = await Reports(s).GetAsync(query, default);
        report.Logged.Should().ContainSingle().Which.Kcal.Should().Be(2000);
    }

    [Fact]
    public async Task Only_the_days_of_the_period_take_part_and_the_average_starts_before_it()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        await using var other = new UserScope(fixture, await fixture.CreateUserAsync());
        var (from, to) = (Today.AddDays(-20), Today.AddDays(-10));
        foreach (var (day, kg) in new[] { (-21, 84m), (-20, 82m), (-15, 81m), (-10, 80m), (-9, 70m) })
        {
            await s.Bodyweights.SetAsync(Today.AddDays(day), kg, default);
        }

        await other.Bodyweights.SetAsync(from, 120, default);
        s.Db.MaintenanceEstimates.Add(new MaintenanceEstimate { UserId = s.UserId, CalculatedOn = Today.AddDays(-30), EstimatedTdeeKcal = 2500, TargetKcal = 2300 });
        s.Db.FoodLog.AddRange(
            Eaten(s.UserId, from.AddDays(-1), 9000, 1, 1, 1),
            Eaten(s.UserId, from, 2000, 100, 200, 80), Eaten(s.UserId, from, 200, 20, 20, 4),
            Eaten(s.UserId, to, 2600, 140, 300, 90),
            Eaten(s.UserId, to.AddDays(-1), 150, 5, 5, 5));
        var exercise = s.Db.Exercises.First();
        s.Db.Sessions.AddRange(
            Workout(s.UserId, from.AddDays(-1), exercise.Id, sets: (500, 10, false)),
            Workout(s.UserId, from, exercise.Id, sets: [(20, 10, true), (60, 10, false), (60, 8, false)]),
            Workout(s.UserId, to, exercise.Id, sets: (50, 10, false)));
        await s.Db.SaveChangesAsync();

        var report = await Reports(s).GetAsync(new(from, to), default);

        report.Error.Should().BeNull();
        report.WeighIns.Select(w => w.Value).Should().Equal(82, 81, 80);
        // Seven days back from each weigh-in, also from before the period: (84 + 82) / 2, (84 + 82 + 81) / 3, (81 + 80) / 2.
        report.Average.Select(w => Math.Round(w.Value, 2)).Should().Equal(83, 82.33m, 80.5m);
        report.Line!.Slope.Should().Be(-0.2m, "2 kg in 10 days");
        report.Logged.Select(d => (d.Date, d.Kcal, d.ProteinG, d.CarbsG, d.FatG)).Should().Equal((from, 2200m, 120m, 220m, 84m), (to, 2600m, 140m, 300m, 90m));
        report.Logged.Select(PeriodReport.Balance).Should().Equal(-300, 100);
        report.Statistics.WeightKg.Should().Be(new SampleSummary(3, 81, 81, 80, 82, 1));
        report.Statistics.Kcal.Should().Be(new SampleSummary(2, 2400, 2400, 2200, 2600, 282.8427m));
        report.Statistics.BalanceKcal.Should().Be(-100);
        report.Statistics.Deviation.Should().Be(new TargetDeviation(2, 100, 200, 1), "2200 is 100 under the target of 2300 and within 5% of it, and 2600 is 300 over");
        // 60 · 10 + 60 · 8 + 50 · 10
        report.Training.Should().Be(new TrainingTotals(2, TimeSpan.FromHours(2), 3, 1580));
        report.TrainingGroups.Sum(w => w.TonnageKg).Should().Be(1580);
        report.TrainingGroups.Should().OnlyContain(w => w.Start.DayOfWeek == DayOfWeek.Monday);
        report.TrainingGroups[0].Start.Should().BeOnOrBefore(from);
        report.FoodGroups.Select(g => (g.Start, g.Days)).Should().Equal((from, 1), (to, 1));
    }

    [Fact]
    public async Task Today_is_not_counted_in_the_food_since_it_is_not_over()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.Db.FoodLog.AddRange(Eaten(s.UserId, Today, 500, 30, 50, 10), Eaten(s.UserId, Today.AddDays(-1), 2000, 100, 200, 60));
        await s.Db.SaveChangesAsync();

        (await Reports(s).GetAsync(new(), default)).Logged.Should().ContainSingle().Which.Date.Should().Be(Today.AddDays(-1));
    }

    [Fact]
    public async Task A_workout_left_open_counts_as_four_hours()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var exercise = s.Db.Exercises.First();
        var forgotten = Workout(s.UserId, Today.AddDays(-5), exercise.Id, sets: (50, 10, false));
        forgotten.EndedAt = forgotten.StartedAt.AddHours(48);
        s.Db.Sessions.AddRange(forgotten, Workout(s.UserId, Today.AddDays(-2), exercise.Id, sets: (50, 10, false)));
        await s.Db.SaveChangesAsync();

        (await Reports(s).GetAsync(new(), default)).Training.Duration.Should().Be(TimeSpan.FromHours(5));
    }

    [Fact]
    public async Task By_week_and_by_month_the_days_are_put_together_in_the_calendar_of_the_person()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        await using var other = new UserScope(fixture, await fixture.CreateUserAsync());
        // Sunday 31 May 2026 ends a week and a month, and Monday 1 June begins both.
        var (sunday, monday) = (new DateOnly(2026, 5, 31), new DateOnly(2026, 6, 1));
        s.Db.FoodLog.AddRange(
            Eaten(s.UserId, sunday, 2000, 100, 200, 80),
            Eaten(s.UserId, monday, 1000, 50, 100, 40), Eaten(s.UserId, monday, 1200, 70, 120, 40),
            Eaten(s.UserId, monday.AddDays(6), 2600, 140, 300, 90),
            Eaten(s.UserId, monday.AddDays(2), 150, 5, 5, 5), // too little to count
            Eaten(s.UserId, monday.AddDays(7), 1800, 90, 180, 60));
        var exercise = s.Db.Exercises.First();
        var atNight = Workout(s.UserId, sunday, exercise.Id, sets: [(20, 10, true), (60, 10, false)]);
        (atNight.StartedAt, atNight.EndedAt) = (new(2026, 5, 31, 22, 30, 0, TimeSpan.Zero), new(2026, 5, 31, 23, 30, 0, TimeSpan.Zero));
        s.Db.Sessions.AddRange(atNight, Workout(s.UserId, sunday, exercise.Id, sets: (50, 10, false)), Workout(s.UserId, monday.AddDays(6), exercise.Id, sets: (40, 10, false)));
        await s.Db.SaveChangesAsync();
        other.Db.FoodLog.Add(Eaten(other.UserId, monday, 5000, 1, 1, 1));
        other.Db.Sessions.Add(Workout(other.UserId, monday, exercise.Id, sets: (500, 10, false)));
        await other.Db.SaveChangesAsync();

        var weeks = await Reports(s).GetAsync(new(sunday, monday.AddDays(20), PeriodGrouping.Week), default);

        weeks.FoodGroups.Should().Equal(
            new FoodGroup(sunday.AddDays(-6), 1, 2000, 100, 200, 80),
            new FoodGroup(monday, 2, 2400, 130, 260, 85),
            new FoodGroup(monday.AddDays(7), 1, 1800, 90, 180, 60));
        // 22:30 UTC on Sunday is already Monday in Sofia.
        weeks.TrainingGroups.Should().Equal(
            new TrainingGroup(sunday.AddDays(-6), 1, 500), new TrainingGroup(monday, 2, 1000),
            new TrainingGroup(monday.AddDays(7), 0, 0), new TrainingGroup(monday.AddDays(14), 0, 0));

        var months = await Reports(s).GetAsync(new(sunday, monday.AddDays(20), PeriodGrouping.Month), default);
        months.FoodGroups.Select(g => (g.Start, g.Days, g.Kcal)).Should().Equal((new DateOnly(2026, 5, 1), 1, 2000m), (monday, 3, 2200m));
        months.TrainingGroups.Select(g => (g.Start, g.Workouts, g.TonnageKg)).Should().Equal((new DateOnly(2026, 5, 1), 1, 500m), (monday, 2, 1000m));
        months.TrainingGroups.Sum(g => g.TonnageKg).Should().Be(months.Training.TonnageKg);
    }

    [Fact]
    public async Task For_one_muscle_only_its_exercises_count()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        Exercise One(Muscle muscle) => s.Db.Exercises.First(e => e.PrimaryMuscle == muscle);
        var mixed = Workout(s.UserId, Today.AddDays(-3), One(Muscle.Chest).Id, sets: [(20, 10, true), (60, 10, false), (60, 10, false)]);
        mixed.Exercises.Add(Workout(s.UserId, Today, One(Muscle.Back).Id, sets: (100, 5, false)).Exercises[0]);
        s.Db.Sessions.AddRange(mixed,
            Workout(s.UserId, Today.AddDays(-2), One(Muscle.Back).Id, sets: (80, 5, false)),
            Workout(s.UserId, Today.AddDays(-1), One(Muscle.Calves).Id, sets: (40, 10, true)));
        await s.Db.SaveChangesAsync();
        async Task<TrainingTotals> With(Muscle? muscle) => (await Reports(s).GetAsync(new(Muscle: muscle), default)).Training;

        (await With(null)).Should().Be(new TrainingTotals(3, TimeSpan.FromHours(3), 4, 2100));
        (await With(Muscle.Chest)).Should().Be(new TrainingTotals(1, null, 2, 1200), "how long the chest exercises took isn't known");
        (await With(Muscle.Back)).Should().Be(new TrainingTotals(2, null, 2, 900));
        (await With(Muscle.Calves)).Workouts.Should().Be(0, "it only has a warm-up");
        (await With(Muscle.Abs)).Workouts.Should().Be(0);
    }

    [Fact]
    public async Task Choices_that_do_not_exist_are_ignored_and_the_page_needs_a_sign_in()
    {
        var (client, _) = await app.SignedInUserAsync();
        (await client.GetAsync("/progress/report?by=Year&muscle=99&from=yesterday")).StatusCode.Should().Be(HttpStatusCode.OK);

        using var stranger = app.CreateClient(new() { AllowAutoRedirect = false });
        (await stranger.GetAsync("/progress/report")).StatusCode.Should().NotBe(HttpStatusCode.OK);
    }

    public static TheoryData<DateOnly?, DateOnly?, DateOnly, DateOnly, string?> Periods
    {
        get
        {
            var today = new DateOnly(2027, 4, 29);
            var usual = new DateOnly(2027, 4, 1);
            return new()
            {
                { null, null, usual, today, null },
                { null, new(2027, 3, 29), new(2027, 3, 1), new(2027, 3, 29), null },
                { new(2027, 4, 20), null, new(2027, 4, 20), today, null },
                { new(2027, 4, 20), new(2027, 5, 20), new(2027, 4, 20), today, null },
                { new(2026, 4, 29), today, new(2026, 4, 29), today, null },
                { new(2026, 4, 28), today, usual, today, "Choose a period of a year or less." },
                { new(2027, 4, 20), new(2027, 4, 19), usual, today, "The start has to be before the end." },
                { new(2027, 5, 1), new(2027, 5, 20), usual, today, "The start can't be a day in the future." },
                { new(1, 1, 1), new(1, 1, 2), usual, today, "That day is too far back." },
                { null, new(1, 1, 2), usual, today, "That day is too far back." },
                { null, new(2000, 1, 28), usual, today, "That day is too far back." }, // four weeks back is still 1999
                { null, new(2000, 1, 29), new(2000, 1, 1), new(2000, 1, 29), null },
            };
        }
    }

    [Theory]
    [MemberData(nameof(Periods))]
    public void A_period_that_cannot_be_shown_falls_back_to_the_last_four_weeks(DateOnly? from, DateOnly? to, DateOnly first, DateOnly last, string? error)
    {
        ReportService.Period(from, to, new(2027, 4, 29)).Should().Be((first, last, error is null ? null : new Core.Text.LocalText(error)));
    }

    [Fact]
    public async Task The_page_shows_the_statistics_and_a_value_for_every_day_in_the_charts()
    {
        var (client, userId) = await app.SignedInUserAsync();
        await using var s = new UserScope(fixture, userId);
        async Task<string> PageAsync(string path) => WebUtility.HtmlDecode(await client.GetStringAsync(path));
        var empty = await PageAsync("/progress/report");
        empty.Should().Contain("needs at least 3 weigh-ins").And.Contain("No food logged in this period").And.Contain("No finished workouts");

        foreach (var (day, kg) in new[] { (-4, 82m), (-3, 81m), (-1, 80.5m) })
        {
            await s.Bodyweights.SetAsync(Today.AddDays(day), kg, default);
        }

        s.Db.FoodLog.Add(Eaten(userId, Today.AddDays(-2), 2000, 100, 200, 60));
        await s.Db.SaveChangesAsync();

        var period = $"from={Today.AddDays(-5):yyyy-MM-dd}&to={Today:yyyy-MM-dd}";
        var html = await PageAsync($"/progress/report?{period}&by=week");

        Regex.Replace(html, "\\s+", "").Should().Contain("<td>81.17<spanclass=\"row-sub\"style=\"display:block\">±0.76</span></td><td>81.00</td><td>80.50</td><td>82.00</td>"); // 243.5 / 3, √(1.1667 / 2)
        html.Should().Contain("name=\"by\" value=\"Week\" checked");
        var charts = JsonNode.Parse(Regex.Match(html, "id=\"report-data\">(.*?)</script>", RegexOptions.Singleline).Groups[1].Value)!;
        charts["shares"]!.AsArray().Select(v => (int)v!).Should().Equal(23, 46, 31); // 400, 800 and 540 of 1740
        charts["macros"]!["protein"]!.AsArray().Where(v => v is not null).Should().ContainSingle().Which!.GetValue<decimal>().Should().Be(100);
        var data = charts["weight"]!;
        data["raw"]!.AsArray().Select(v => (decimal?)v).Should().Equal(null, 82, 81, null, 80.5m, null);
        data["labels"]!.AsArray().Should().HaveCount(6);
        data["line"]!.AsArray().Select(v => v is null).Should().Equal(true, false, false, false, false, true);
        (await PageAsync("/progress")).Should().Contain("href=\"/progress/report\"");

        (await PageAsync("/progress/report?from=2020-01-01&to=2027-01-01")).Should().Contain("Choose a period of a year or less.");
    }
}
