namespace Plate.Core.Training;

/// <summary>
/// The energy used in a workout: MET × kg × hours (SPEC 14.8). It is shown and doesn't change the calorie target, whose
/// activity level already includes training.
/// </summary>
public static class EnergyBurned
{
    /// <summary>
    /// The Compendium of Physical Activities (2024), code 02054: resistance training, several exercises, 8 to 15
    /// repetitions. 1 MET is the energy used at rest, about 1 kcal per kg per hour.
    /// </summary>
    public const decimal ResistanceTrainingMet = 3.5m;

    /// <summary>A workout left open is counted as at most this long.</summary>
    public static readonly TimeSpan LongestWorkout = TimeSpan.FromHours(4);

    /// <summary>The time of a workout that counts: up to <see cref="LongestWorkout"/>.</summary>
    public static TimeSpan CountedTime(TimeSpan duration) =>
        duration < TimeSpan.Zero ? TimeSpan.Zero : duration > LongestWorkout ? LongestWorkout : duration;

    /// <summary>In whole kcal.</summary>
    public static int Kcal(decimal weightKg, TimeSpan duration, decimal met = ResistanceTrainingMet) =>
        (int)Math.Round(met * weightKg * (decimal)CountedTime(duration).TotalHours, MidpointRounding.AwayFromZero);
}
