using FluentAssertions;
using Plate.Core.Analysis;

namespace Plate.Core.Tests;

/// <summary>Mean, median, moving average and linear regression (SPEC 14.7), against values calculated by hand.</summary>
public class StatisticsTests
{
    private static readonly DateOnly First = new(2027, 3, 1);

    private static List<DayValue> Daily(params double[] values) => values.Select((v, i) => new DayValue(First.AddDays(i), (decimal)v)).ToList();

    [Fact]
    public void An_odd_number_of_values_has_the_middle_one_as_its_median()
    {
        // In order: 79, 80, 81, 82, 95. The mean is 417 / 5; one high value pulls it up and leaves the median alone.
        Statistics.Describe([81m, 95m, 79m, 80m, 82m]).Should().Be(new SampleSummary(5, 83.4m, 81m, 79m, 95m));
    }

    [Fact]
    public void An_even_number_of_values_has_the_mean_of_the_two_in_the_middle()
    {
        Statistics.Describe([4m, 1m, 3m, 10m]).Should().Be(new SampleSummary(4, 4.5m, 3.5m, 1m, 10m));
    }

    [Fact]
    public void One_value_is_its_own_mean_and_median_and_none_give_nothing()
    {
        Statistics.Describe([80m]).Should().Be(new SampleSummary(1, 80m, 80m, 80m, 80m));
        Statistics.Describe([]).Should().BeNull();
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
