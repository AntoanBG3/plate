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

/// <summary>The report for a period (SPEC 14.10): which days take part, and what the page shows.</summary>
public class ReportTests(PostgresFixture fixture) : IDisposable, IClassFixture<PostgresFixture>
{
    private readonly AppFactory app = new(fixture);

    public void Dispose() => app.Dispose();

    private static DateOnly Today => UserClock.Today(DateTimeOffset.UtcNow, UserProfile.DefaultTimeZoneId);

    private static ReportService Reports(UserScope s)
    {
        var profiles = new ProfileService(s.Db, TimeProvider.System);
        return new(s.Db, profiles, s.Bodyweights, new BodyAnalytics(s.Db, s.Bodyweights), new WorkoutEnergy(s.Db, s.Bodyweights, profiles));
    }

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
        // 60 · 10 + 60 · 8 + 50 · 10; two hours at 82 and 80 kg: 3.5 · 82 + 3.5 · 80.
        report.Training.Should().Be(new TrainingTotals(2, TimeSpan.FromHours(2), 3, 1580, 567));
        report.TrainingGroups.Sum(w => w.TonnageKg).Should().Be(1580, "the database adds up the same as Tonnage");
        report.TrainingGroups.Should().OnlyContain(w => w.Start.DayOfWeek == DayOfWeek.Monday);
        report.TrainingGroups[0].Start.Should().BeOnOrBefore(from);
        report.FoodGroups.Should().BeEmpty();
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
            Eaten(s.UserId, sunday, 2000.5m, 100, 200, 80), // the half goes up in the days and in the weeks
            Eaten(s.UserId, monday, 1000, 50, 100, 40), Eaten(s.UserId, monday, 1200, 70, 120, 40),
            Eaten(s.UserId, monday.AddDays(6), 2600, 140, 300, 90),
            Eaten(s.UserId, monday.AddDays(2), 150, 5, 5, 5), // too little to count
            Eaten(s.UserId, monday.AddDays(7), 1800, 90, 180, 60));
        var exercise = s.Db.Exercises.First(e => e.Category == ExerciseCategory.Strength);
        var atNight = Workout(s.UserId, sunday, exercise.Id, sets: [(20, 10, true), (60, 10, false)]);
        (atNight.StartedAt, atNight.EndedAt) = (new(2026, 5, 31, 22, 30, 0, TimeSpan.Zero), new(2026, 5, 31, 23, 30, 0, TimeSpan.Zero));
        s.Db.Sessions.AddRange(atNight, Workout(s.UserId, sunday, exercise.Id, sets: (50, 10, false)), Workout(s.UserId, monday.AddDays(6), exercise.Id, sets: (40, 10, false)));
        await s.Db.SaveChangesAsync();
        other.Db.FoodLog.Add(Eaten(other.UserId, monday, 5000, 1, 1, 1));
        other.Db.Sessions.Add(Workout(other.UserId, monday, exercise.Id, sets: (500, 10, false)));
        await other.Db.SaveChangesAsync();

        var weeks = await Reports(s).GetAsync(new(sunday, monday.AddDays(20), PeriodGrouping.Week), default);

        weeks.FoodGroups.Should().Equal(
            new FoodGroup(sunday.AddDays(-6), 1, 2001, 100, 200, 80),
            new FoodGroup(monday, 2, 2400, 130, 260, 85),
            new FoodGroup(monday.AddDays(7), 1, 1800, 90, 180, 60));
        // 22:30 UTC on Sunday is already Monday in Sofia.
        weeks.TrainingGroups.Should().Equal(
            new TrainingGroup(sunday.AddDays(-6), 1, 500, 0), new TrainingGroup(monday, 2, 1000, 0),
            new TrainingGroup(monday.AddDays(7), 0, 0, 0), new TrainingGroup(monday.AddDays(14), 0, 0, 0));

        var months = await Reports(s).GetAsync(new(sunday, monday.AddDays(20), PeriodGrouping.Month), default);
        months.FoodGroups.Select(g => (g.Start, g.Days, g.Kcal)).Should().Equal((new DateOnly(2026, 5, 1), 1, 2001m), (monday, 3, 2200m));
        months.TrainingGroups.Select(g => (g.Start, g.Workouts, g.TonnageKg)).Should().Equal((new DateOnly(2026, 5, 1), 1, 500m), (monday, 2, 1000m));
        months.TrainingGroups.Sum(g => g.TonnageKg).Should().Be(months.Training.TonnageKg);

        // The same weeks as Core makes from the days, so the two can't drift apart.
        foreach (var by in new[] { PeriodGrouping.Week, PeriodGrouping.Month })
        {
            var report = await Reports(s).GetAsync(new(sunday, monday.AddDays(20), by), default);
            Statistics.Means(report.Logged.Select(d => new DayValue(d.Date, d.Kcal!.Value)), by).Should().Equal(report.FoodGroups.Select(g => new DayValue(g.Start, g.Kcal)));
        }
    }

    [Fact]
    public async Task The_filters_leave_only_the_exercises_of_the_kind_and_the_muscle()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        await s.Bodyweights.SetAsync(Today.AddDays(-9), 80, default);
        Exercise One(ExerciseCategory kind, Muscle muscle) => s.Db.Exercises.First(e => e.Category == kind && e.PrimaryMuscle == muscle);
        var cardio = s.Db.Exercises.First(e => e.Category == ExerciseCategory.Cardio);
        // An hour: 30 minutes of cardio, and the rest shared by the four strength sets.
        var mixed = Workout(s.UserId, Today.AddDays(-3), One(ExerciseCategory.Strength, Muscle.Chest).Id, sets: [(20, 10, true), (60, 10, false), (60, 10, false)]);
        mixed.Exercises.AddRange(
            Workout(s.UserId, Today, One(ExerciseCategory.Strength, Muscle.Back).Id, sets: (100, 5, false)).Exercises[0],
            Workout(s.UserId, Today, cardio.Id, sets: (0, 0, false)).Exercises[0]);
        mixed.Exercises[2].Sets[0].DurationSeconds = 1800;
        s.Db.Sessions.AddRange(mixed, Workout(s.UserId, Today.AddDays(-2), One(ExerciseCategory.Strength, Muscle.Back).Id, sets: (80, 5, false)));
        await s.Db.SaveChangesAsync();
        async Task<PeriodReport> With(ExerciseCategory? kind, Muscle? muscle) => await Reports(s).GetAsync(new(Kind: kind, Muscle: muscle), default);

        var all = await With(null, null);
        (all.Training.Workouts, all.Training.TonnageKg, all.Training.Duration).Should().Be((2, 2100m, TimeSpan.FromHours(2)));

        // 3 of the 4 sets that share the 30 minutes: 3.5 · 80 · 0.375 h = 105 kcal.
        (await With(null, Muscle.Chest)).Training.Should().Be(new TrainingTotals(1, null, 2, 1200, 105));
        var back = await With(ExerciseCategory.Strength, Muscle.Back);
        (back.Training.Workouts, back.Training.WorkingSets, back.Training.TonnageKg).Should().Be((2, 2, 900m));
        back.TrainingGroups.Sum(g => g.TonnageKg).Should().Be(900);

        var run = await With(ExerciseCategory.Cardio, null);
        run.Training.Should().Be(new TrainingTotals(1, TimeSpan.FromMinutes(30), 1, 0, (int)Math.Round(cardio.Met!.Value * 80 * 0.5m, MidpointRounding.AwayFromZero)));
        var chart = ReportCharts.From(run).Training;
        (chart.Unit, chart.Values.Sum()).Should().Be(("min", 30m));

        var nothing = await With(ExerciseCategory.Stretching, null);
        (nothing.Training.Workouts, nothing.Training.BurnedKcal).Should().Be((0, null));
        nothing.TrainingGroups.Should().OnlyContain(g => g.Workouts == 0);
    }

    [Fact]
    public async Task The_address_of_the_data_needs_a_sign_in_and_ignores_filters_that_do_not_exist()
    {
        var (client, _) = await app.SignedInUserAsync();

        var response = await client.GetAsync("/progress/report/data?by=Year&kind=Swimming&muscle=99");
        response.EnsureSuccessStatusCode();
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/json");
        JsonNode.Parse(await response.Content.ReadAsStringAsync())!["shares"].Should().BeNull();

        using var stranger = app.CreateClient(new() { AllowAutoRedirect = false });
        (await stranger.GetAsync("/progress/report/data")).StatusCode.Should().NotBe(HttpStatusCode.OK);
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
    public async Task Progress_has_the_balance_the_macros_and_the_weekly_volume_of_the_last_four_weeks()
    {
        var (client, userId) = await app.SignedInUserAsync();
        await using var s = new UserScope(fixture, userId);
        string[] charts = ["balance-chart", "shares-chart", "training-chart"];
        (await client.GetStringAsync("/progress")).Should().NotContainAny(charts, "a new account isn't shown empty cards");

        s.Db.MaintenanceEstimates.Add(new MaintenanceEstimate { UserId = userId, CalculatedOn = Today.AddDays(-40), EstimatedTdeeKcal = 2500, TargetKcal = 2300 });
        s.Db.FoodLog.AddRange(Eaten(userId, Today.AddDays(-2), 2000, 100, 200, 60), Eaten(userId, Today.AddDays(-35), 4000, 1, 1, 1));
        s.Db.Sessions.Add(Workout(userId, Today.AddDays(-3), s.Db.Exercises.First(e => e.Category == ExerciseCategory.Strength).Id, sets: (50, 10, false)));
        await s.Db.SaveChangesAsync();

        var html = WebUtility.HtmlDecode(await client.GetStringAsync("/progress"));
        html.Should().ContainAll(charts).And.Contain("−500").And.Contain("Protein 23%");
        var data = JsonNode.Parse(Regex.Match(html, "id=\"report-data\">(.*?)</script>", RegexOptions.Singleline).Groups[1].Value)!;
        data["balance"]!["values"]!.AsArray().Where(v => v is not null).Should().ContainSingle().Which!.GetValue<decimal>().Should().Be(-500);
        data["training"]!["values"]!.AsArray().Sum(v => (decimal)v!).Should().Be(500);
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
        var address = Regex.Match(html, "data-report-data=\"(.*?)\"").Groups[1].Value;
        address.Should().Be($"/progress/report/data?{period}&by=Week");
        var charts = JsonNode.Parse(await client.GetStringAsync(address))!;
        charts["shares"]!.AsArray().Select(v => (int)v!).Should().Equal(23, 46, 31); // 400, 800 and 540 of 1740
        charts["macros"]!["protein"]!.AsArray().Where(v => v is not null).Should().ContainSingle().Which!.GetValue<decimal>().Should().Be(100);
        var data = charts["weight"]!;
        data["raw"]!.AsArray().Select(v => (decimal?)v).Should().Equal(null, 82, 81, null, 80.5m, null);
        data["labels"]!.AsArray().Should().HaveCount(6);
        data["line"]!.AsArray().Select(v => v is null).Should().Equal(true, false, false, false, false, true);
        (await PageAsync("/progress")).Should().Contain("href=\"/progress/report\"");

        var stretch = Workout(userId, Today.AddDays(-2), s.Db.Exercises.First(e => e.Category == ExerciseCategory.Stretching).Id, sets: (0, 0, false));
        stretch.Exercises[0].Sets[0].DurationSeconds = 150;
        s.Db.Sessions.Add(stretch);
        await s.Db.SaveChangesAsync();
        (await PageAsync($"/progress/report?{period}&kind=Stretching&by=week")).Should().Contain("3 min").And.NotContain("2 min");
        JsonNode.Parse(await client.GetStringAsync($"/progress/report/data?{period}&kind=Stretching&by=week"))!["training"]!["values"]!.AsArray().Sum(v => (decimal)v!).Should().Be(3);
        (await PageAsync("/progress/report?from=2020-01-01&to=2027-01-01")).Should().Contain("Choose a period of a year or less.");
    }
}
