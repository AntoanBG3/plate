using FluentAssertions;
using Plate.Core.Analysis;

namespace Plate.Core.Tests;

/// <summary>The line through values by day (SPEC 5.13), against values calculated by hand.</summary>
public class LinearRegressionTests
{
    private static readonly DateOnly First = new(2027, 3, 1);

    private static List<DayValue> Daily(params double[] values) => values.Select((v, i) => new DayValue(First.AddDays(i), (decimal)v)).ToList();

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
