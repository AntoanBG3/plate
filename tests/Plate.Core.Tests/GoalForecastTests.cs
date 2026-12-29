using FluentAssertions;
using Plate.Core.Analysis;
using Plate.Core.Domain;

namespace Plate.Core.Tests;

/// <summary>When the goal weight is reached (SPEC 5.13).</summary>
public class GoalForecastTests
{
    private static readonly DateOnly Today = new(2027, 4, 1);

    /// <summary>One weigh-in a day up to today, ending at <paramref name="last"/> after changing by <paramref name="perDay"/> each day.</summary>
    private static List<DayValue> Steady(decimal last, decimal perDay, int days = 29) =>
        Enumerable.Range(0, days).Select(i => new DayValue(Today.AddDays(-i), last - perDay * i)).ToList();

    [Fact]
    public void A_cut_and_a_bulk_reach_the_goal_on_the_day_the_line_does()
    {
        // 2 kg at 0.1 kg a day.
        GoalForecast.For(Steady(80, -0.1m), Today, Goal.Cut, 78).Should().Match<GoalForecast>(f => f.Kind == ForecastKind.Reaches && f.Date == Today.AddDays(20));
        GoalForecast.For(Steady(70, 0.1m), Today, Goal.Bulk, 72).Should().Match<GoalForecast>(f => f.Kind == ForecastKind.Reaches && f.Date == Today.AddDays(20));
        // 2.05 kg: not on day 20 yet.
        GoalForecast.For(Steady(80.05m, -0.1m), Today, Goal.Cut, 78).Date.Should().Be(Today.AddDays(21));
    }

    [Fact]
    public void A_goal_already_reached_has_no_date()
    {
        GoalForecast.For(Steady(78, -0.1m), Today, Goal.Cut, 78).Kind.Should().Be(ForecastKind.AlreadyThere);
        GoalForecast.For(Steady(77, -0.1m), Today, Goal.Cut, 78).Kind.Should().Be(ForecastKind.AlreadyThere);
        GoalForecast.For(Steady(73, 0.1m), Today, Goal.Bulk, 72).Kind.Should().Be(ForecastKind.AlreadyThere);
    }

    [Fact]
    public void A_weight_that_stays_or_moves_the_other_way_never_reaches_it()
    {
        GoalForecast.For(Steady(80, 0), Today, Goal.Cut, 78).Kind.Should().Be(ForecastKind.WrongWay);
        GoalForecast.For(Steady(80, 0.05m), Today, Goal.Cut, 78).Kind.Should().Be(ForecastKind.WrongWay);
        GoalForecast.For(Steady(70, -0.05m), Today, Goal.Bulk, 72).Kind.Should().Be(ForecastKind.WrongWay);
    }

    [Fact]
    public void A_date_over_two_years_away_is_not_given()
    {
        GoalForecast.For(Steady(80, -0.01m), Today, Goal.Cut, 72.7m).Should().Match<GoalForecast>(f => f.Kind == ForecastKind.Reaches && f.Date == Today.AddDays(730));
        GoalForecast.For(Steady(80, -0.01m), Today, Goal.Cut, 72.6m).Kind.Should().Be(ForecastKind.TooFar);
    }

    [Fact]
    public void Too_few_weigh_ins_or_too_few_days_give_no_line()
    {
        GoalForecast.RecentLine([], Today).Should().BeNull();
        // Six weigh-ins, however far apart, then seven of them two weeks apart.
        GoalForecast.RecentLine(Enumerable.Range(0, 6).Select(i => new DayValue(Today.AddDays(-4 * i), 80)), Today).Should().BeNull();
        GoalForecast.RecentLine(Steady(80, -0.1m, 14), Today).Should().BeNull("the first and the last are 13 days apart");
        GoalForecast.RecentLine(Steady(80, -0.1m, 15), Today).Should().NotBeNull();
        GoalForecast.For(Steady(80, -0.1m, 6), Today, Goal.Cut, 78).Should().Be(new GoalForecast(ForecastKind.TooFewWeighIns));
        GoalForecast.For(Steady(80, -0.1m, 14), Today, Goal.Cut, 78).Should().Be(new GoalForecast(ForecastKind.TooFewDays, SpanDays: 13));
    }

    [Fact]
    public void Without_a_weigh_in_for_over_a_week_there_is_no_date()
    {
        GoalForecast Last(int daysAgo) => GoalForecast.For(Steady(80, -0.1m).Where(w => w.Date <= Today.AddDays(-daysAgo)).ToList(), Today, Goal.Cut, 75);

        Last(7).Kind.Should().Be(ForecastKind.Reaches);
        Last(8).Should().Be(new GoalForecast(ForecastKind.NoRecentWeighIn));
    }

    [Fact]
    public void Only_the_last_four_weeks_count()
    {
        // Gained for months, and has been losing for the last four weeks. A weigh-in dated tomorrow isn't counted.
        var weighIns = Steady(80, -0.1m).Concat(Enumerable.Range(29, 60).Select(i => new DayValue(Today.AddDays(-i), 70))).Append(new DayValue(Today.AddDays(1), 200)).ToList();

        var line = GoalForecast.RecentLine(weighIns, Today)!;

        (line.Count, line.Slope).Should().Be((29, -0.1m));
    }

    [Fact]
    public void Scattered_weigh_ins_give_a_rough_date()
    {
        var scattered = Steady(80, -0.05m).Select((w, i) => w with { Value = w.Value + (i % 2 == 0 ? 1.5m : -1.5m) }).ToList();

        GoalForecast.For(scattered, Today, Goal.Cut, 78).Should().Match<GoalForecast>(f => f.Kind == ForecastKind.Reaches && f.Rough);
        GoalForecast.For(Steady(80, -0.05m), Today, Goal.Cut, 78).Rough.Should().BeFalse();
    }
}
