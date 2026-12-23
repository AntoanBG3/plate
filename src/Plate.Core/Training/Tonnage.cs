namespace Plate.Core.Training;

/// <summary>The volume of training in kg: weight × repetitions, added up over the working sets (SPEC 14.10).</summary>
public static class Tonnage
{
    /// <summary>Warm-ups don't count. A bodyweight exercise counts only the weight added to it.</summary>
    public static decimal Of(IEnumerable<LoggedSet> sets) => sets.Where(s => !s.IsWarmup).Sum(s => s.WeightKg * s.Reps);
}
