using Plate.Core.Training;

namespace Plate.Core.Analytics;

/// <summary>Estimated one-rep max, Epley formula (SPEC 5.2).</summary>
public static class OneRepMax
{
    public const int MaxReps = 12;

    /// <summary>Null outside 1 to 12 reps or without a positive weight.</summary>
    /// <param name="rpe">Reps left in reserve count as done, as long as the sum stays within the 12 the formula is good for.</param>
    public static decimal? Estimate(decimal weightKg, int reps, decimal? rpe = null)
    {
        if (reps < 1 || reps > MaxReps || weightKg <= 0)
        {
            return null;
        }

        var possible = reps + (rpe is { } rated ? Effort.InReserve(rated) : 0);
        if (possible > MaxReps) possible = reps;
        return possible == 1 ? weightKg : weightKg * (1 + possible / 30m);
    }

    /// <summary>The best estimate among a session's working sets, or null if none qualify.</summary>
    public static decimal? Best(IEnumerable<LoggedSet> sets) =>
        sets.Where(s => !s.IsWarmup).Select(s => Estimate(EffectiveLoad.For(s), s.WorkingReps, s.Rpe)).Max();
}
