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

        var report = await Reports(s).GetAsync(from, to, default);

        report.Error.Should().BeNull();
        report.WeighIns.Select(w => w.Value).Should().Equal(82, 81, 80);
        // Seven days back from each weigh-in, also from before the period: (84 + 82) / 2, (84 + 82 + 81) / 3, (81 + 80) / 2.
        report.Average.Select(w => Math.Round(w.Value, 2)).Should().Equal(83, 82.33m, 80.5m);
        report.Line!.Slope.Should().Be(-0.2m, "2 kg in 10 days");
        report.Logged.Select(d => (d.Date, d.Kcal, d.ProteinG, d.CarbsG, d.FatG)).Should().Equal((from, 2200m, 120m, 220m, 84m), (to, 2600m, 140m, 300m, 90m));
        report.Logged.Select(PeriodReport.Balance).Should().Equal(-300, 100);
        report.Statistics.WeightKg.Should().Be(new SampleSummary(3, 81, 81, 80, 82));
        report.Statistics.Kcal.Should().Be(new SampleSummary(2, 2400, 2400, 2200, 2600));
        report.Statistics.BalanceKcal.Should().Be(-100);
        // 60 · 10 + 60 · 8 + 50 · 10; two hours at 82 and 80 kg: 3.5 · 82 + 3.5 · 80.
        report.Training.Should().Be(new TrainingTotals(2, TimeSpan.FromHours(2), 3, 1580, 567));
        report.Weeks.Sum(w => w.Kg).Should().Be(1580);
        report.Weeks.Should().OnlyContain(w => w.Monday.DayOfWeek == DayOfWeek.Monday);
        report.Weeks[0].Monday.Should().BeOnOrBefore(from);
    }

    [Fact]
    public async Task Today_is_not_counted_in_the_food_since_it_is_not_over()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.Db.FoodLog.AddRange(Eaten(s.UserId, Today, 500, 30, 50, 10), Eaten(s.UserId, Today.AddDays(-1), 2000, 100, 200, 60));
        await s.Db.SaveChangesAsync();

        (await Reports(s).GetAsync(null, null, default)).Logged.Should().ContainSingle().Which.Date.Should().Be(Today.AddDays(-1));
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

        (await Reports(s).GetAsync(null, null, default)).Training.Duration.Should().Be(TimeSpan.FromHours(5));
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

        var html = await PageAsync($"/progress/report?from={Today.AddDays(-5):yyyy-MM-dd}&to={Today:yyyy-MM-dd}");

        Regex.Replace(html, "\\s+", "").Should().Contain("<td>81.17</td><td>81.00</td><td>80.50</td><td>82.00</td>"); // 243.5 / 3
        var data = JsonNode.Parse(Regex.Match(html, "id=\"report-weight-data\">(.*?)</script>").Groups[1].Value)!;
        data["raw"]!.AsArray().Select(v => (decimal?)v).Should().Equal(null, 82, 81, null, 80.5m, null);
        data["labels"]!.AsArray().Should().HaveCount(6);
        data["line"]!.AsArray().Select(v => v is null).Should().Equal(true, false, false, false, false, true);
        (await PageAsync("/progress")).Should().Contain("href=\"/progress/report\"");
        (await PageAsync("/progress/report?from=2020-01-01&to=2027-01-01")).Should().Contain("Choose a period of a year or less.");
    }
}
