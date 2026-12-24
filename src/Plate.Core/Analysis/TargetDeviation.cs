namespace Plate.Core.Analysis;

/// <summary>What was eaten on a day and the target in force on it.</summary>
public record EatenAndTarget(decimal Kcal, decimal TargetKcal);

/// <summary>How far the eaten calories were from the target (SPEC 14.7).</summary>
/// <param name="Days">The days with both.</param>
/// <param name="MeanKcal">With its sign: days above and below the target cancel out, so it says where the average day is.</param>
/// <param name="MeanAbsoluteKcal">Without the sign: how far off a day usually is, in either direction.</param>
/// <param name="DaysOnTarget">Days within <see cref="Recommendations.TargetTolerance"/> of their target.</param>
public record TargetDeviation(int Days, decimal MeanKcal, decimal MeanAbsoluteKcal, int DaysOnTarget)
{
    /// <summary>Null when there are no days.</summary>
    public static TargetDeviation? Of(IReadOnlyCollection<EatenAndTarget> days) => days.Count == 0 ? null : new TargetDeviation(
        days.Count,
        days.Average(d => d.Kcal - d.TargetKcal),
        days.Average(d => Math.Abs(d.Kcal - d.TargetKcal)),
        days.Count(d => Math.Abs(d.Kcal - d.TargetKcal) <= d.TargetKcal * Recommendations.TargetTolerance));
}
