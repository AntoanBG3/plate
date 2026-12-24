namespace Plate.Core.Analysis;

/// <summary>A value measured on a day, such as a weight.</summary>
public readonly record struct DayValue(DateOnly Date, decimal Value);

/// <summary>A straight line through values by day: y = Intercept + Slope · x, where x is 1 on <paramref name="First"/>.</summary>
/// <param name="Slope">The change per day.</param>
/// <param name="R2">The coefficient of determination, 0 to 1: the share of the ups and downs that the line explains.</param>
public record TrendLine(DateOnly First, decimal Intercept, decimal Slope, decimal R2, int Count)
{
    /// <summary>The day's number, counted from 1 on the first day with a value.</summary>
    public int DayNumber(DateOnly date) => date.DayNumber - First.DayNumber + 1;

    /// <summary>The value of the line on a day, also before or after the measured days.</summary>
    public decimal On(DateOnly date) => Intercept + Slope * DayNumber(date);
}

/// <summary>Simple linear regression by the method of least squares (SPEC 5.13).</summary>
public static class LinearRegression
{
    /// <summary>
    /// The line with the smallest sum of squared distances to the values. Null with fewer than two different days, when
    /// no single line is the best one.
    /// </summary>
    public static TrendLine? Fit(IReadOnlyCollection<DayValue> values)
    {
        if (values.Select(v => v.Date).Distinct().Take(2).Count() < 2)
        {
            return null;
        }

        var first = values.Min(v => v.Date);
        var points = values.Select(v => (X: (decimal)(v.Date.DayNumber - first.DayNumber + 1), Y: v.Value)).ToList();
        var meanX = points.Average(p => p.X);
        var meanY = points.Average(p => p.Y);
        var sumXY = points.Sum(p => (p.X - meanX) * (p.Y - meanY));
        var sumXX = points.Sum(p => (p.X - meanX) * (p.X - meanX));
        var sumYY = points.Sum(p => (p.Y - meanY) * (p.Y - meanY));

        var slope = sumXY / sumXX;
        // Values that are all the same lie on the line exactly.
        var r2 = sumYY == 0 ? 1m : sumXY * sumXY / (sumXX * sumYY);
        return new TrendLine(first, meanY - slope * meanX, slope, r2, points.Count);
    }
}
