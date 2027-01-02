using Plate.Core.Analytics;
using Plate.Core.Domain;

namespace Plate.Core.Training;

/// <summary>One finished workout's working sets of an exercise, in the order they were done.</summary>
public record DoneSets(DateOnly Date, IReadOnlyList<LoggedSet> Sets);

public record DatedValue(DateOnly Date, decimal Value);

/// <summary>An exercise at a glance, for the sheet inside a workout (SPEC 5.2).</summary>
/// <param name="Best">The best e1RM, or the longest hold in seconds of a timed exercise, on the day it was first reached.</param>
/// <param name="Heaviest">The heaviest weight used, or the least help on an assisted exercise; null when no weight was.</param>
/// <param name="Series">The best of each of the last sessions that have one, oldest first.</param>
/// <param name="Sessions">The last sessions, newest first.</param>
/// <param name="RecentBest">As <paramref name="Best"/>, but of the last <see cref="RecentDays"/> days: what the account can do now.</param>
public record ExerciseHistory(DatedValue? Best, DatedValue? Heaviest, IReadOnlyList<DatedValue> Series, IReadOnlyList<DoneSets> Sessions, DatedValue? RecentBest = null)
{
    public const int SeriesCount = 10;
    public const int SessionCount = 8;
    public const int RecentDays = 90;

    /// <param name="sessions">Newest first. They are listed as they were typed.</param>
    /// <param name="load">How dumbbells count in the comparisons; null as in the newest session.</param>
    public static ExerciseHistory Of(IReadOnlyList<DoneSets> sessions, bool timed, bool assisted, DateOnly today, DumbbellLoad? load = null)
    {
        var counted = load ?? sessions.SelectMany(s => s.Sets).FirstOrDefault()?.Load.DumbbellLoad ?? DumbbellLoad.Total;
        // An own exercise can change between repetitions and time; sets of the other kind are listed but not compared.
        var oldestFirst = sessions.Reverse()
            .Select(s => (s.Date, Sets: s.Sets.Where(x => x.Seconds is not null == timed && (timed || x.Reps > 0)).Select(x => x.CountedAs(counted)).ToList()))
            .ToList();
        var bests = oldestFirst
            .Select(s => (s.Date, Value: timed ? s.Sets.Max(x => (decimal?)x.Seconds) : OneRepMax.Best(s.Sets)))
            .Where(s => s.Value is not null)
            .Select(s => new DatedValue(s.Date, Math.Round(s.Value!.Value, 1)))
            .ToList();
        var weights = oldestFirst
            .SelectMany(s => s.Sets.Select(x => new DatedValue(s.Date, x.WeightKg)))
            .Where(w => assisted || w.Value > 0)
            .ToList();
        return new ExerciseHistory(
            bests.MaxBy(b => b.Value),
            assisted ? weights.MinBy(w => w.Value) : weights.MaxBy(w => w.Value),
            bests.TakeLast(SeriesCount).ToList(),
            sessions.Take(SessionCount).ToList(),
            bests.Where(b => b.Date > today.AddDays(-RecentDays)).MaxBy(b => b.Value));
    }
}
