namespace Plate.Core.Training;

/// <param name="Kcal">For the whole workout, rounded once, so it can differ by a little from the sum of the exercises.</param>
/// <param name="PerExercise">In the order the exercises were given.</param>
public record BurnedEnergy(int Kcal, IReadOnlyList<int> PerExercise);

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

    /// <summary>
    /// The energy of a workout from what was done in it. Cardio and stretching count for their logged time, and the rest
    /// of the workout is divided between the strength sets. A workout with nothing logged counts as strength from start to end.
    /// </summary>
    public static BurnedEnergy Of(decimal weightKg, TimeSpan duration, IReadOnlyList<DoneExercise> exercises)
    {
        if (exercises.All(e => e.Sets == 0))
        {
            return new BurnedEnergy(Kcal(weightKg, duration), exercises.Select(_ => 0).ToList());
        }

        var timed = TimeSpan.FromSeconds(exercises.Where(e => e.Category.IsTimed()).Sum(e => e.Seconds));
        var strengthSets = exercises.Where(e => !e.Category.IsTimed()).Sum(e => e.Sets);
        var left = CountedTime(CountedTime(duration) - timed);
        var strengthSetTime = strengthSets == 0 ? TimeSpan.Zero : left / strengthSets;

        var kcal = exercises.Select(e => (ICalorieCalculator)ExerciseEffort.Of(e, strengthSetTime)).Select(c => c.Kcal(weightKg)).ToList();
        return new BurnedEnergy(Round(kcal.Sum()), kcal.Select(Round).ToList());
    }

    // Dividing the time loses less than a thousandth of a kcal, which must not turn a half into less than a half.
    private static int Round(decimal kcal) => (int)Math.Round(Math.Round(kcal, 3), MidpointRounding.AwayFromZero);
}
