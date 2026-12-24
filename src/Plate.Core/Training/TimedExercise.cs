using Plate.Core.Domain;

namespace Plate.Core.Training;

/// <summary>What a new exercise in a workout starts with. Null leaves the profile's default.</summary>
/// <param name="DurationSeconds">The time of a set; null for strength, which has repetitions.</param>
public record ExercisePlan(int? WorkingSets, int? DurationSeconds, int? RestSeconds);

/// <summary>Cardio and stretching are measured in time, not in weight and repetitions (SPEC 14.12).</summary>
public static class TimedExercise
{
    /// <summary>The MET values offered for a user's own cardio exercise: a stationary bike in the Compendium (2024), codes 01210, 01216 and 01228.</summary>
    public const decimal EasyMet = 3.5m;
    public const decimal ModerateMet = 5.0m;
    public const decimal HardMet = 8.0m;

    public static bool IsTimed(this ExerciseCategory category) => category != ExerciseCategory.Strength;

    /// <summary>The seconds in one unit of the time field: cardio is typed in minutes, stretching in seconds.</summary>
    public static int SecondsPerUnit(this ExerciseCategory category) => category == ExerciseCategory.Cardio ? 60 : 1;

    public static ExercisePlan PlanFor(ExerciseCategory category) => category switch
    {
        ExerciseCategory.Cardio => new ExercisePlan(1, 20 * 60, 60),
        ExerciseCategory.Stretching => new ExercisePlan(2, 30, 30),
        _ => new ExercisePlan(null, null, null),
    };
}
