namespace Plate.Core.Nutrition;

/// <summary>A measured weight on a day.</summary>
public record WeighIn(DateOnly Date, decimal WeightKg);

/// <summary>One day of the trend: the weigh-in if there was one, and the smoothed weight.</summary>
/// <param name="Starts">The trend starts here, at the first weigh-in or again after a long gap; it can't be compared with the days before.</param>
public record TrendPoint(DateOnly Date, decimal? RawKg, decimal TrendKg, bool Starts = false);

/// <summary>Trend weight (SPEC 5.4): an exponential moving average that ignores day-to-day water swings.</summary>
public static class TrendWeight
{
    public const decimal Alpha = 0.1m;

    /// <summary>
    /// A weigh-in this many days after the previous one starts the trend again. Otherwise a weight from years ago, added
    /// later or typed with a wrong year, would still pull today's trend after weeks of new weigh-ins.
    /// </summary>
    public const int RestartAfterDays = 28;

    /// <summary>
    /// One point per day from the first weigh-in through <paramref name="through"/>, seeded with the first weigh-in
    /// and again with one that comes <see cref="RestartAfterDays"/> or more after the previous one.
    /// Days without a weigh-in carry the previous trend forward unchanged. Empty when there is no weigh-in by then.
    /// </summary>
    public static List<TrendPoint> Series(IEnumerable<WeighIn> weighIns, DateOnly through)
    {
        var byDay = new Dictionary<DateOnly, decimal>();
        foreach (var w in weighIns.Where(w => w.Date <= through))
        {
            byDay[w.Date] = w.WeightKg;
        }

        if (byDay.Count == 0)
        {
            return [];
        }

        var first = byDay.Keys.Min();
        var series = new List<TrendPoint>(through.DayNumber - first.DayNumber + 1);
        var trend = byDay[first];
        DateOnly? last = null;
        for (var day = first; day <= through; day = day.AddDays(1))
        {
            decimal? raw = byDay.TryGetValue(day, out var w) ? w : null;
            var starts = false;
            if (raw is { } r)
            {
                starts = last is not { } previous || day.DayNumber - previous.DayNumber >= RestartAfterDays;
                trend = starts ? r : trend + Alpha * (r - trend);
                last = day;
            }

            series.Add(new TrendPoint(day, raw, trend, starts));
        }

        return series;
    }

    /// <summary>The trend on the given day, or null before the first weigh-in.</summary>
    public static decimal? On(IEnumerable<WeighIn> weighIns, DateOnly day) =>
        Series(weighIns, day) is { Count: > 0 } s ? s[^1].TrendKg : null;

    /// <summary>How much the trend moved over these consecutive days, or null for fewer than two or when it started again among them.</summary>
    public static decimal? Change(IReadOnlyList<TrendPoint> days) =>
        days.Count < 2 || days.Skip(1).Any(p => p.Starts) ? null : days[^1].TrendKg - days[0].TrendKg;

    /// <summary>The trend on two days, or null when there was none yet on the first or it started again in between.</summary>
    public static (decimal FromKg, decimal ToKg)? Between(IEnumerable<WeighIn> weighIns, DateOnly from, DateOnly to)
    {
        var series = Series(weighIns, to);
        return series.FindLastIndex(p => p.Starts) is var start and >= 0 && series[start].Date <= from
            ? (series[from.DayNumber - series[0].Date.DayNumber].TrendKg, series[^1].TrendKg)
            : null;
    }
}
