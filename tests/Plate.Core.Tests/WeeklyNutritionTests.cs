using FluentAssertions;
using Plate.Core.Domain;
using Plate.Core.Nutrition;

namespace Plate.Core.Tests;

public class WeeklyNutritionTests
{
    private static readonly DateOnly Today = new(2026, 10, 5);

    // 80 kg cutting 0.5% at 2,060 kcal: protein minimum 130, fat floor 45 (MacroTargetsTests).
    private static readonly MacroTarget Targets = MacroTargets.Calculate(2060,
        new UserProfile { Goal = Goal.Cut, TargetRatePercentPerWeek = 0.5m, HeightCm = 180, BirthYear = 1996 }, 80m, Today)!;

    private static DaySummary Day(int daysAgo, decimal kcal, decimal protein, decimal fat, decimal? fiber = null, decimal fiberCoverage = 1) =>
        new(Today.AddDays(-daysAgo), new Totals(kcal, protein, 200, fat, fiber), new DayQuality(fiber, fiberCoverage, null, 0));

    [Theory]
    [InlineData(600)]
    [InlineData(150)]
    public void Marking_a_partial_day_excludes_it_from_weekly_intake_and_counts_it_as_missing(int partialKcal)
    {
        var entries = Enumerable.Range(1, 4).Select(n => new FoodLogEntry
        {
            UserId = "a", Date = Today.AddDays(-n), Kcal = n == 1 ? partialKcal : 2000,
        }).AsQueryable();
        var days = new FoodDay[]
        {
            new() { UserId = "a", Date = Today.AddDays(-1), Incomplete = true },
            new() { UserId = "a", Date = Today.AddDays(-2), Note = "Lunch out" },
            new() { UserId = "b", Date = Today.AddDays(-3), Incomplete = true },
        };
        var intake = FoodDay.CompleteEntries(entries, days.AsQueryable()).ToDictionary(e => e.Date, e => e.Kcal);
        var week = WeeklyNutrition.Calculate(intake.Select(i => Day(Today.DayNumber - i.Key.DayNumber, i.Value, 120, 45)), Targets, Today)!;
        (week.LoggedDays, week.Kcal).Should().Be((3, 2000m));
        var weights = Enumerable.Range(1, 14).Select(n => new WeighIn(Today.AddDays(-n), 80)).ToArray();
        AdaptiveMaintenance.Calculate(new(Today, 2000, null, weights, intake))!.Missing.FoodDays.Should().Be(7);
    }

    [Fact]
    public void Averages_logged_days_and_counts_days_that_reached_the_minimums()
    {
        var week = WeeklyNutrition.Calculate([
            Day(1, 2000, 150, 60, 30),
            Day(2, 2100, 120, 40, 20),
            Day(3, 2200, 135, 50, 25),
            Day(4, 150, 10, 5),          // under 200 kcal: not logged
        ], Targets, Today)!;

        week.LoggedDays.Should().Be(3);
        week.Kcal.Should().Be(2100);
        week.ProteinG.Should().Be(135);
        week.FatG.Should().Be(50);
        week.ProteinMinDays.Should().Be(2);
        week.FatFloorDays.Should().Be(2);
        (week.FiberG, week.FiberDays).Should().Be((25m, 3));
    }

    [Fact]
    public void Counts_days_in_target_for_every_row()
    {
        var t = Targets;
        DaySummary D(int ago, decimal kcal, decimal carbs, decimal fat, decimal? fiber, decimal? sat, decimal coverage = 1) =>
            new(Today.AddDays(-ago), new Totals(kcal, t.ProteinMinG, carbs, fat, fiber, sat), new DayQuality(fiber, coverage, sat, coverage));

        var week = WeeklyNutrition.Calculate([
            D(1, 2060, t.CarbsMinG, t.FatMaxG, t.FiberMinG, t.SaturatedFatMaxG),              // all in target, on the bounds
            D(2, 2266, t.CarbsMaxG + 1, t.FatMinG - 1, t.FiberMinG - 1, t.SaturatedFatMaxG + 1), // kcal exactly +10%, the rest out
            D(3, 1800, t.CarbsMaxG, t.FatMinG, 50, 50, coverage: 0.5m),                         // kcal out; fiber and sat not known well enough
        ], t, Today, targetKcal: 2060)!;

        week.KcalDays.Should().Be(2);
        week.CarbsDays.Should().Be(2);
        week.FatDays.Should().Be(2);
        (week.FiberMinDays, week.FiberDays).Should().Be((1, 2));
        (week.SaturatedFatMaxDays, week.SaturatedFatDays).Should().Be((1, 2));
        WeeklyNutrition.Calculate([D(1, 2060, 0, 0, null, null), D(2, 2060, 0, 0, null, null), D(3, 2060, 0, 0, null, null)], t, Today)!
            .KcalDays.Should().Be(0, "without a calorie target nothing is counted");
    }

    [Fact]
    public void A_day_counts_by_the_totals_the_Food_day_shows()
    {
        var t = Targets;
        // An even bound: Math.Round takes the half down to it, as the Food day does; away from zero would pass it.
        var max = t.CarbsMaxG % 2 == 0 ? t.CarbsMaxG : t.CarbsMaxG - 1;
        t = t with { CarbsMaxG = max };
        var days = Enumerable.Range(1, 3).Select(ago => new DaySummary(Today.AddDays(-ago), new Totals(2060, 130, max + 0.5m, 60), new DayQuality(null, 0, null, 0)));

        WeeklyNutrition.Calculate(days, t, Today)!.CarbsDays.Should().Be(3);
    }

    [Fact]
    public void Fiber_averages_only_days_known_well_enough()
    {
        var week = WeeklyNutrition.Calculate([
            Day(1, 2000, 150, 60, 30),
            Day(2, 2000, 150, 60, 6, fiberCoverage: 0.79m),
            Day(3, 2000, 150, 60, 20, fiberCoverage: 0.8m),
        ], Targets, Today)!;

        (week.FiberG, week.FiberDays).Should().Be((25m, 2));
        week.SaturatedFatG.Should().BeNull("no day had it known");
    }

    [Fact]
    public void Days_outside_the_7_days_before_today_are_ignored()
    {
        var week = WeeklyNutrition.Calculate([Day(0, 3000, 200, 90), Day(1, 2000, 150, 60), Day(2, 2000, 150, 60), Day(7, 2000, 150, 60), Day(8, 9000, 0, 0)], Targets, Today)!;

        week.LoggedDays.Should().Be(3);
        week.Kcal.Should().Be(2000);
    }

    [Fact]
    public void Fewer_than_3_logged_days_show_nothing() =>
        WeeklyNutrition.Calculate([Day(1, 2000, 150, 60), Day(2, 2000, 150, 60), Day(3, 100, 5, 2)], Targets, Today).Should().BeNull();
}
