using Plate.Core.Domain;

namespace Plate.Core.Training;

/// <param name="Index">Its place in the whole ramp, which a removed one is remembered by.</param>
public record WarmupRung(int Index, SetTarget Target);

/// <summary>Warm-up sets that lead up to the working weight (SPEC 5.16).</summary>
public static class WarmupRamp
{
    /// <summary>With less than this on the bar, the empty bar is warm-up enough.</summary>
    private const decimal MinOnBarKg = 20m;

    private static readonly (decimal Share, int Reps)[] OnBar = [(0.4m, 5), (0.6m, 3), (0.8m, 2)];
    private static readonly (decimal Share, int Reps)[] WithoutBar = [(0.5m, 8), (0.75m, 4)];

    /// <summary>Lightest first. Every rung can be loaded, is heavier than the one before it and lighter than the working weight.</summary>
    /// <param name="barKg">The bar the plates go on; null when the exercise has none and moves in increments.</param>
    public static IReadOnlyList<SetTarget> For(decimal workingKg, decimal? barKg, IReadOnlyCollection<decimal> platesKg, decimal incrementKg)
    {
        var rungs = new List<SetTarget>();
        void Add(decimal kg, int reps)
        {
            if (kg > (rungs.Count > 0 ? rungs[^1].WeightKg : 0) && kg < workingKg) rungs.Add(new SetTarget(kg, reps));
        }

        if (barKg is not { } bar)
        {
            foreach (var (share, reps) in WithoutBar)
            {
                Add(incrementKg > 0 ? Progression.RoundDown(workingKg * share, incrementKg) : 0, reps);
            }
            return rungs;
        }

        Add(bar, 10);
        if (workingKg >= bar + MinOnBarKg)
        {
            foreach (var (share, reps) in OnBar)
            {
                Add(PlateMath.PerSide(workingKg * share, bar, platesKg).TotalKg, reps);
            }
        }
        return rungs;
    }

    /// <summary>
    /// For an exercise in a workout: up to the first set it suggests. None for holds, for bodyweight alone, nor on an
    /// assisted machine, where a share of the help would be harder than all of it.
    /// </summary>
    public static IReadOnlyList<SetTarget> For(SessionExercise exercise, ProgressionSuggestion? suggestion, decimal? barKg, IReadOnlyCollection<decimal> platesKg) =>
        Leads(exercise) && suggestion is { Sets: [{ WeightKg: > 0 } first, ..] } ? For(first.WeightKg, barKg, platesKg, exercise.WeightIncrementKg) : [];

    public static bool Leads(SessionExercise exercise) => exercise is { IsTimed: false, IsAssisted: false };

    /// <summary>
    /// The rungs still to do. A warm-up already logged stands for the rung nearest to it, so the rest are the ones that
    /// were left on screen.
    /// </summary>
    public static IReadOnlyList<WarmupRung> Left(IReadOnlyList<SetTarget> ramp, SessionExercise exercise)
    {
        var left = ramp.Select((target, i) => new WarmupRung(i, target)).Where(r => (exercise.WarmupRungsRemoved & (1 << r.Index)) == 0).ToList();
        foreach (var done in exercise.Sets.Where(s => s.IsWarmup).OrderBy(s => s.SetNumber))
        {
            if (left.MinBy(r => Math.Abs(r.Target.WeightKg - done.WeightKg)) is { } nearest) left.Remove(nearest);
        }
        return left;
    }
}
