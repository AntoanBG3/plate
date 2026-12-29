using Plate.Core.Domain;

namespace Plate.Core.Analysis;

/// <summary>Whether the goal weight can be forecast, and why not when it can't.</summary>
public enum ForecastKind
{
    /// <summary>The line reaches the goal weight on <see cref="GoalForecast.Date"/>.</summary>
    Reaches,

    /// <summary>The line is already at the goal weight or past it.</summary>
    AlreadyThere,

    /// <summary>The weight stays the same or moves away from the goal.</summary>
    WrongWay,

    /// <summary>At this pace the goal is more than <see cref="GoalForecast.MaxDays"/> days away.</summary>
    TooFar,

    /// <summary>There are too few weigh-ins.</summary>
    TooFewWeighIns,

    /// <summary>There are enough weigh-ins, but the first and the last are too close together.</summary>
    TooFewDays,

    /// <summary>The last weigh-in is more than <see cref="GoalForecast.MaxDaysSinceWeighIn"/> days old.</summary>
    NoRecentWeighIn,
}

/// <summary>When the goal weight is reached if the weight keeps changing as it did in the last four weeks (SPEC 5.13).</summary>
/// <param name="Line">The regression line; null when there are too few weigh-ins, too few days between them or no recent one.</param>
/// <param name="Date">Only for <see cref="ForecastKind.Reaches"/>.</param>
/// <param name="SpanDays">Only for <see cref="ForecastKind.TooFewDays"/>: the days from the first weigh-in to the last.</param>
public record GoalForecast(ForecastKind Kind, TrendLine? Line = null, DateOnly? Date = null, int? SpanDays = null)
{
    /// <summary>The weigh-ins used: those of today and of this many days before it.</summary>
    public const int WindowDays = 28;
    public const int MinWeighIns = 7;

    /// <summary>The first and the last weigh-in must be at least this many days apart: water alone moves the weight by a kilogram in a few days.</summary>
    public const int MinSpanDays = 14;

    /// <summary>After more days than this without a weigh-in the line says where the weight was going, not where it is.</summary>
    public const int MaxDaysSinceWeighIn = 7;

    /// <summary>Two years. A date further away says only that the weight isn't really changing.</summary>
    public const int MaxDays = 730;

    /// <summary>Below this the weigh-ins are scattered so much that the date is only a rough guess.</summary>
    public const decimal GoodFitR2 = 0.5m;

    public decimal? KgPerWeek => Line?.Slope * 7m;

    public bool Rough => Line is { R2: < GoodFitR2 };

    /// <summary>
    /// The line through the weigh-ins of the last four weeks, or null when they are too few to show a direction. The
    /// recommendations read the weekly change from the same line.
    /// </summary>
    public static TrendLine? RecentLine(IEnumerable<DayValue> weighIns, DateOnly today)
    {
        var recent = Recent(weighIns, today);
        return recent.Count < MinWeighIns || Span(recent) < MinSpanDays ? null : LinearRegression.Fit(recent);
    }

    private static List<DayValue> Recent(IEnumerable<DayValue> weighIns, DateOnly today) =>
        weighIns.Where(w => w.Date >= today.AddDays(-WindowDays) && w.Date <= today).ToList();

    private static int Span(List<DayValue> recent) => recent.Max(w => w.Date).DayNumber - recent.Min(w => w.Date).DayNumber;

    /// <param name="goal">A cut or a bulk; which way the goal weight has to be reached from.</param>
    public static GoalForecast For(IReadOnlyCollection<DayValue> weighIns, DateOnly today, Goal goal, decimal goalKg)
    {
        var recent = Recent(weighIns, today);
        if (recent.Count < MinWeighIns)
        {
            return new GoalForecast(ForecastKind.TooFewWeighIns);
        }

        if (today.DayNumber - recent.Max(w => w.Date).DayNumber > MaxDaysSinceWeighIn)
        {
            return new GoalForecast(ForecastKind.NoRecentWeighIn);
        }

        if (RecentLine(weighIns, today) is not { } line)
        {
            return new GoalForecast(ForecastKind.TooFewDays, SpanDays: Span(recent));
        }

        // Down on a cut, up on a bulk.
        var left = goal == Goal.Cut ? line.On(today) - goalKg : goalKg - line.On(today);
        if (left <= 0)
        {
            return new GoalForecast(ForecastKind.AlreadyThere, line);
        }

        var pace = goal == Goal.Cut ? -line.Slope : line.Slope;
        if (pace <= 0)
        {
            return new GoalForecast(ForecastKind.WrongWay, line);
        }

        // The whole day by whose end the line has reached the goal.
        var days = Math.Ceiling(left / pace);
        return days > MaxDays
            ? new GoalForecast(ForecastKind.TooFar, line)
            : new GoalForecast(ForecastKind.Reaches, line, today.AddDays((int)days));
    }
}
