using FluentAssertions;
using Plate.Core.Analysis;
using Plate.Core.Nutrition;

namespace Plate.Core.Tests;

/// <summary>Mean, median, deviations, moving average and linear regression (SPEC 14.7), against values calculated by hand.</summary>
public class StatisticsTests
{
    private static readonly DateOnly First = new(2027, 3, 1);

    private static List<DayValue> Daily(params double[] values) => values.Select((v, i) => new DayValue(First.AddDays(i), (decimal)v)).ToList();

    [Fact]
    public void An_odd_number_of_values_has_the_middle_one_as_its_median()
    {
        // In order: 79, 80, 81, 82, 95. The mean is 417 / 5; one high value pulls it up and leaves the median alone.
        // The squares of the differences: 5.76 + 134.56 + 19.36 + 11.56 + 1.96 = 173.2, and √(173.2 / 4) = 6.5803.
        Statistics.Describe([81m, 95m, 79m, 80m, 82m]).Should().Be(new SampleSummary(5, 83.4m, 81m, 79m, 95m, 6.5803m));
    }

    [Fact]
    public void An_even_number_of_values_has_the_mean_of_the_two_in_the_middle()
    {
        // 0.25 + 12.25 + 2.25 + 30.25 = 45, and √(45 / 3) = 3.8730.
        Statistics.Describe([4m, 1m, 3m, 10m]).Should().Be(new SampleSummary(4, 4.5m, 3.5m, 1m, 10m, 3.8730m));
    }

    [Fact]
    public void One_value_is_its_own_mean_and_median_and_none_give_nothing()
    {
        Statistics.Describe([80m]).Should().Be(new SampleSummary(1, 80m, 80m, 80m, 80m, null));
        Statistics.Describe([]).Should().BeNull();
    }

    [Fact]
    public void Equal_values_have_no_deviation()
    {
        Statistics.StandardDeviation([80m, 80m, 80m]).Should().Be(0);
        Statistics.StandardDeviation([]).Should().BeNull();
    }

    [Fact]
    public void Days_above_and_below_the_target_cancel_out_only_in_the_mean_with_a_sign()
    {
        // -200, +110, 0 and +210: 120 / 4 = 30, and 520 / 4 = 130. 5% of 2200 is exactly 110, and 5% of 2000 is 100.
        TargetDeviation.Of([new(1800, 2000), new(2310, 2200), new(2200, 2200), new(2210, 2000)])
            .Should().Be(new TargetDeviation(4, 30, 130, 2));
        TargetDeviation.Of([]).Should().BeNull();
    }

    [Fact]
    public void Means_by_week_start_on_Monday_and_by_month_on_the_first()
    {
        // 28 February 2027 is a Sunday, and 1 March a Monday.
        List<DayValue> values = [new(new(2027, 3, 8), 30), new(new(2027, 2, 28), 10), new(new(2027, 3, 1), 20), new(new(2027, 3, 7), 40)];

        Statistics.Means(values, PeriodGrouping.Week).Should().Equal(
            new DayValue(new(2027, 2, 22), 10), new DayValue(new(2027, 3, 1), 30), new DayValue(new(2027, 3, 8), 30));
        Statistics.Means(values, PeriodGrouping.Month).Should().Equal(new DayValue(new(2027, 2, 1), 10), new DayValue(new(2027, 3, 1), 30));
        Statistics.Means(values, PeriodGrouping.Day).Select(v => v.Value).Should().Equal(10, 20, 40, 30);
    }

    [Fact]
    public void A_period_has_every_group_it_touches()
    {
        PeriodGrouping.Week.Between(new(2026, 12, 31), new(2027, 1, 11)).Should().Equal(new DateOnly(2026, 12, 28), new DateOnly(2027, 1, 4), new DateOnly(2027, 1, 11));
        PeriodGrouping.Month.Between(new(2026, 11, 30), new(2027, 1, 1)).Should().Equal(new DateOnly(2026, 11, 1), new DateOnly(2026, 12, 1), new DateOnly(2027, 1, 1));
        PeriodGrouping.Day.Between(First, First.AddDays(2)).Should().Equal(First, First.AddDays(1), First.AddDays(2));
    }

    [Fact]
    public void The_shares_of_the_macronutrients_are_of_their_calories()
    {
        // 150 · 4 + 250 · 4 + 100 · 9 = 600 + 1000 + 900 = 2500.
        MacroShares.Of(150, 250, 100).Should().Be(new MacroShares(24, 40, 36));
        MacroShares.Of(0, 0, 0).Should().BeNull();
    }

    [Fact]
    public void The_moving_average_is_the_mean_of_the_last_days()
    {
        Statistics.MovingAverage(Daily(3, 6, 9, 12, 0), 3).Select(v => v.Value).Should().Equal(3, 4.5m, 6, 9, 7);
    }

    [Fact]
    public void Days_without_a_value_take_no_part_in_the_moving_average()
    {
        var values = new List<DayValue> { new(First.AddDays(9), 86), new(First, 80), new(First.AddDays(3), 83), new(First.AddDays(16), 90) };

        // Day 10 looks back to day 4: 83 and 86. Day 17 looks back to day 11 and finds only itself.
        Statistics.MovingAverage(values).Should().Equal(
            new DayValue(First, 80), new DayValue(First.AddDays(3), 81.5m), new DayValue(First.AddDays(9), 84.5m), new DayValue(First.AddDays(16), 90));
        Statistics.MovingAverage([]).Should().BeEmpty();
    }

    [Fact]
    public void Regression_finds_the_line_that_points_lie_on()
    {
        // y = 90 - 0.5x for x = 1, 2, 4.
        var line = LinearRegression.Fit([new(First, 89.5m), new(First.AddDays(1), 89), new(First.AddDays(3), 88)])!;

        (line.Intercept, line.Slope, line.R2, line.Count).Should().Be((90m, -0.5m, 1m, 3));
        line.On(First.AddDays(9)).Should().Be(85);
    }

    [Fact]
    public void Regression_goes_between_scattered_points()
    {
        // x = 1..5, y = 2, 4, 5, 4, 5. Means 3 and 4; Σ(x-3)(y-4) = 6, Σ(x-3)² = 10, Σ(y-4)² = 6.
        var line = LinearRegression.Fit(Daily(2, 4, 5, 4, 5))!;

        (line.Slope, line.Intercept, line.R2).Should().Be((0.6m, 2.2m, 0.6m)); // 6/10, 4 - 0.6·3, 36/60
    }

    [Fact]
    public void Regression_needs_two_different_days_and_a_flat_line_fits_equal_values()
    {
        LinearRegression.Fit([]).Should().BeNull();
        LinearRegression.Fit([new(First, 80)]).Should().BeNull();
        LinearRegression.Fit(Daily(80, 80, 80)).Should().Be(new TrendLine(First, 80, 0, 1, 3));
    }
}
