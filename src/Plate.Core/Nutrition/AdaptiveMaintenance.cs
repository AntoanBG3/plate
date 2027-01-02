using Plate.Core.Analysis;
using Plate.Core.Domain;

namespace Plate.Core.Nutrition;

/// <param name="Today">The user's current day. The window ends the day before, because today's log is incomplete.</param>
/// <param name="PriorKcal">The starting estimate (stated maintenance or the NASEM 2023 estimate), if it can be computed.</param>
/// <param name="LastAdaptiveKcal">The most recent estimate that was calculated from logged data, if any.</param>
/// <param name="WeighIns">All of the user's weigh-ins.</param>
/// <param name="IntakeByDay">Total kcal logged per day; days with nothing logged can be left out.</param>
/// <param name="RecentAdaptive">How many adaptive estimates the last <see cref="AdaptiveMaintenance.RecentDays"/> days have: the more, the surer the last one.</param>
public record MaintenanceInput(
    DateOnly Today,
    int? PriorKcal,
    int? LastAdaptiveKcal,
    IReadOnlyCollection<WeighIn> WeighIns,
    IReadOnlyDictionary<DateOnly, decimal> IntakeByDay,
    int RecentAdaptive = 0);

/// <summary>What still has to be logged before the estimate can be calculated from the logs. All zero when nothing is missing.</summary>
/// <param name="Days">Days that still have to pass since the first weigh-in.</param>
/// <param name="NextWeighInDays">In how many days the last missing weigh-in counts, when those so far are too close together; 0 for at once.</param>
public record AdaptiveMissing(int WeighIns, int FoodDays, int Days, int NextWeighInDays = 0)
{
    public bool Any => WeighIns > 0 || FoodDays > 0 || Days > 0;
}

/// <param name="DaysOfData">Length of the window used, at most <see cref="AdaptiveMaintenance.WindowDays"/>.</param>
/// <param name="LoggingCompleteness">Share of window days with at least 200 kcal logged, 0 to 1.</param>
/// <param name="LowConfidence">The logs of the window alone could be off by more than <see cref="AdaptiveMaintenance.LowConfidenceKcal"/>.</param>
public record MaintenanceResult(
    int TdeeKcal,
    MaintenanceMethod Method,
    int DaysOfData,
    decimal LoggingCompleteness,
    bool LowConfidence,
    AdaptiveMissing Missing);

/// <summary>An estimate as it was stored.</summary>
public record StoredEstimate(DateOnly On, int TdeeKcal, MaintenanceMethod Method);

/// <summary>The weekly adaptive maintenance estimate (SPEC 5.5).</summary>
public static class AdaptiveMaintenance
{
    public const int WindowDays = 28;
    public const int MinWindowDays = 14;
    public const int MinWeighIns = 5;

    /// <summary>The first and last weigh-in of the window are at least this many days apart: water alone moves the weight within days.</summary>
    public const int MinWeighInSpanDays = 10;

    /// <summary>Without a weigh-in for this many days there is nothing new to learn from.</summary>
    public const int StaleWeighInDays = 7;

    public const decimal MinLoggedKcal = 200m;
    public const decimal KcalPerKg = 7700m;

    /// <summary>How far off the starting estimate can be. The error assumed for an adaptive one is this divided by how many there were, plus one.</summary>
    public const decimal PriorErrorKcal = 400m;

    /// <summary>Never assumes less, so that the estimate can always follow a real change.</summary>
    public const decimal MinErrorKcal = 100m;
    public const decimal IntakeErrorKcal = 100m;

    /// <summary>Weight goes up and down by about this much from day to day; a few weigh-ins that happen to lie on a line prove nothing.</summary>
    public const decimal MinScatterKg = 0.6m;
    public const decimal LowConfidenceKcal = 300m;
    public const int MaxWeeklyChangeKcal = 250;
    public const int CadenceDays = 7;
    public const int RecentDays = 56;

    /// <summary>A new estimate is due when there is none yet or the latest is at least 7 days old.</summary>
    public static bool IsDue(DateOnly? lastCalculatedOn, DateOnly today) =>
        lastCalculatedOn is not { } last || today.DayNumber - last.DayNumber >= CadenceDays;

    /// <summary>
    /// Calculates the estimate for <see cref="MaintenanceInput.Today"/>. Returns null when there is neither a prior
    /// nor an earlier adaptive estimate to start from. When the window fails the data checks, the last adaptive
    /// estimate (or the prior) is carried forward with <see cref="MaintenanceMethod.Initial"/>.
    /// </summary>
    public static MaintenanceResult? Calculate(MaintenanceInput input)
    {
        if ((input.LastAdaptiveKcal ?? input.PriorKcal) is not { } previous)
        {
            return null;
        }

        var end = input.Today.AddDays(-1);
        var trend = TrendWeight.Series(input.WeighIns, end);

        // The window can't start before the trend does: at the first weigh-in, or at the one after a long gap.
        var window = trend.Skip(Math.Max(0, trend.FindLastIndex(p => p.Starts))).TakeLast(WindowDays).ToList();
        var days = window.Count;
        var weighIns = window.Where(p => p.RawKg is not null).Select(p => new DayValue(p.Date, p.RawKg!.Value)).ToList();
        var intake = window.Select(p => input.IntakeByDay.GetValueOrDefault(p.Date)).Where(kcal => kcal >= MinLoggedKcal).ToList();
        var loggedShare = days == 0 ? 0 : (decimal)intake.Count / days;
        var missing = Missing(weighIns, intake.Count, days, end);
        if (missing.Any)
        {
            return new MaintenanceResult(previous, MaintenanceMethod.Initial, days, loggedShare, false, missing);
        }

        // Unlogged days are assumed to equal the average, so they drop out of the mean.
        var line = LinearRegression.Fit(weighIns)!;
        var fromLogs = intake.Average() - line.Slope * KcalPerKg;

        // The surer of the two counts more: the logs, by how well the weigh-ins fix the line, or the estimate so far.
        var logsVariance = Square(SlopeErrorKg(line, weighIns) * KcalPerKg) + Square(IntakeErrorKcal);
        var previousVariance = Square(input.LastAdaptiveKcal is null
            ? PriorErrorKcal
            : Math.Max(MinErrorKcal, PriorErrorKcal / (input.RecentAdaptive + 1)));
        var change = previousVariance / (previousVariance + logsVariance) * (fromLogs - previous);
        var tdee = (int)Math.Round(previous + Math.Clamp(change, -MaxWeeklyChangeKcal, MaxWeeklyChangeKcal), MidpointRounding.AwayFromZero);

        return new MaintenanceResult(tdee, MaintenanceMethod.Adaptive, days, loggedShare, logsVariance > Square(LowConfidenceKcal), missing);
    }

    /// <summary>
    /// Works out the estimates after <paramref name="changed"/> again, in order and each as of its own day, once that day
    /// counts or stops counting. Each starts from the one before it, so a half-logged day no longer pulls on any of them,
    /// and repeating this gives the same result. A starting estimate that used no logs is left out: nothing in it changes.
    /// </summary>
    public static IReadOnlyList<(DateOnly On, MaintenanceResult Result)> Redo(
        IEnumerable<StoredEstimate> stored, DateOnly changed, Func<DateOnly, int?> prior,
        IReadOnlyCollection<WeighIn> weighIns, IReadOnlyDictionary<DateOnly, decimal> intakeByDay)
    {
        var ordered = stored.OrderBy(e => e.On).ToList();
        var adaptive = ordered.Where(e => e.On <= changed && e.Method == MaintenanceMethod.Adaptive).ToList();
        var redone = new List<(DateOnly, MaintenanceResult)>();
        foreach (var estimate in ordered.Where(e => e.On > changed))
        {
            var recent = adaptive.Count(a => a.On >= estimate.On.AddDays(-RecentDays));
            if (Calculate(new(estimate.On, prior(estimate.On), adaptive.LastOrDefault()?.TdeeKcal, weighIns, intakeByDay, recent)) is not { } result)
            {
                continue;
            }

            if (result.Method == MaintenanceMethod.Adaptive)
            {
                adaptive.Add(new StoredEstimate(estimate.On, result.TdeeKcal, result.Method));
            }
            else if (estimate.Method == MaintenanceMethod.Initial && adaptive.Count == 0)
            {
                continue;
            }

            redone.Add((estimate.On, result));
        }

        return redone;
    }

    private static AdaptiveMissing Missing(List<DayValue> weighIns, int foodDays, int days, DateOnly end)
    {
        var weighInsMissing = Math.Max(0, MinWeighIns - weighIns.Count);
        if (weighInsMissing == 0
            && (weighIns[^1].Date.DayNumber - weighIns[0].Date.DayNumber < MinWeighInSpanDays
                || end.DayNumber - weighIns[^1].Date.DayNumber >= StaleWeighInDays))
        {
            // There are enough of them, but all from a few days or a while ago.
            weighInsMissing = 1;
        }

        // One more is enough only when it is far enough from the first. While the window itself is short, Days says that.
        var next = weighInsMissing == 1 && days >= MinWindowDays
            ? Math.Max(0, weighIns[0].Date.DayNumber + MinWeighInSpanDays - (end.DayNumber + 1))
            : 0;

        // On two days of every three, rounded up.
        var foodNeeded = (Math.Max(days, MinWindowDays) * 2 + 2) / 3;
        return new AdaptiveMissing(weighInsMissing, Math.Max(0, foodNeeded - foodDays), Math.Max(0, MinWindowDays - days), next);
    }

    /// <summary>The standard error of the line's slope, in kg a day.</summary>
    private static decimal SlopeErrorKg(TrendLine line, List<DayValue> weighIns)
    {
        var meanDay = weighIns.Average(w => (decimal)line.DayNumber(w.Date));
        var spread = weighIns.Sum(w => Square(line.DayNumber(w.Date) - meanDay));
        var scatter = weighIns.Sum(w => Square(w.Value - line.On(w.Date))) / (weighIns.Count - 2);
        return (decimal)Math.Sqrt((double)(Math.Max(scatter, Square(MinScatterKg)) / spread));
    }

    private static decimal Square(decimal value) => value * value;
}
