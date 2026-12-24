namespace Plate.Core.Analysis;

/// <summary>The figures that describe a set of values (SPEC 14.7).</summary>
/// <param name="StandardDeviation">How far the values usually are from their mean; null for a single value, which has nothing to differ from.</param>
public record SampleSummary(int Count, decimal Mean, decimal Median, decimal Min, decimal Max, decimal? StandardDeviation);

/// <summary>Statistics over values by day: mean, median, lowest, highest, standard deviation and the simple moving average (SPEC 14.7).</summary>
public static class Statistics
{
    public const int MovingAverageDays = 7;

    /// <summary>Null when there are no values.</summary>
    public static SampleSummary? Describe(IEnumerable<decimal> values)
    {
        var sorted = values.Order().ToList();
        return sorted.Count == 0 ? null : new SampleSummary(sorted.Count, sorted.Average(), Median(sorted), sorted[0], sorted[^1], StandardDeviation(sorted));
    }

    /// <summary>
    /// Of a sample: the squares of the differences from the mean, added up and divided by one less than their number, and
    /// the square root of that. The logged days are a sample, since some days are never logged.
    /// </summary>
    public static decimal? StandardDeviation(IReadOnlyCollection<decimal> values)
    {
        if (values.Count < 2)
        {
            return null;
        }

        var mean = values.Average();
        var variance = values.Sum(v => (v - mean) * (v - mean)) / (values.Count - 1);
        return Math.Round((decimal)Math.Sqrt((double)variance), 4);
    }

    /// <summary>The mean of the values in each week or month that has any, dated by its first day.</summary>
    public static List<DayValue> Means(IEnumerable<DayValue> values, PeriodGrouping by) => values
        .GroupBy(v => by.StartOf(v.Date))
        .OrderBy(g => g.Key)
        .Select(g => new DayValue(g.Key, g.Average(v => v.Value)))
        .ToList();

    /// <summary>
    /// For each measured day, the mean of the values of the last <paramref name="days"/> days, that day included. A day
    /// without a value takes no part, so a week with three weigh-ins is their mean.
    /// </summary>
    public static List<DayValue> MovingAverage(IEnumerable<DayValue> values, int days = MovingAverageDays)
    {
        var sorted = values.OrderBy(v => v.Date).ToList();
        var result = new List<DayValue>(sorted.Count);
        var first = 0;
        var sum = 0m;
        for (var i = 0; i < sorted.Count; i++)
        {
            sum += sorted[i].Value;
            // Values that are now older than the window leave the sum, so every value is added and taken away once.
            while (sorted[first].Date <= sorted[i].Date.AddDays(-days))
            {
                sum -= sorted[first++].Value;
            }

            result.Add(new DayValue(sorted[i].Date, sum / (i - first + 1)));
        }

        return result;
    }

    /// <summary>The middle value, or the mean of the two in the middle when their number is even.</summary>
    private static decimal Median(List<decimal> sorted)
    {
        var middle = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2m;
    }
}
