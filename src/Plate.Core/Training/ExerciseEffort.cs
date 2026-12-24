using Plate.Core.Domain;

namespace Plate.Core.Training;

/// <summary>What was done of one exercise in a workout, as far as its calories go.</summary>
/// <param name="Met">The exercise's own MET, for cardio.</param>
/// <param name="Sets">All logged sets, warm-ups included: they take time too.</param>
/// <param name="Seconds">The logged time of those sets; 0 for strength.</param>
public record DoneExercise(ExerciseCategory Category, decimal? Met, int Sets, int Seconds);

/// <summary>Something that burns calories.</summary>
public interface ICalorieCalculator
{
    /// <summary>The calories for a person of this weight, not rounded.</summary>
    decimal Kcal(decimal weightKg);
}

/// <summary>
/// One exercise of a workout and the energy it took: MET × kg × hours (SPEC 14.8). Each kind of exercise knows its own
/// MET and how much time it took.
/// </summary>
public abstract class ExerciseEffort : ICalorieCalculator
{
    /// <summary>How many times more energy it takes than rest. 1 MET is about 1 kcal per kg per hour.</summary>
    public abstract decimal Met { get; }

    public abstract TimeSpan Time { get; }

    public decimal Kcal(decimal weightKg) => Met * weightKg * (decimal)Time.TotalHours;

    /// <param name="strengthSetTime">The time of the workout for each strength set, with the rest around it.</param>
    public static ExerciseEffort Of(DoneExercise exercise, TimeSpan strengthSetTime) => exercise.Category switch
    {
        ExerciseCategory.Cardio => new CardioEffort(TimeSpan.FromSeconds(exercise.Seconds), exercise.Met),
        ExerciseCategory.Stretching => new StretchingEffort(TimeSpan.FromSeconds(exercise.Seconds)),
        _ => new StrengthEffort(exercise.Sets, strengthSetTime),
    };
}

/// <summary>Lifting. Its time isn't logged, so each set takes an equal share of what the timed exercises leave of the workout.</summary>
public sealed class StrengthEffort(int sets, TimeSpan setTime) : ExerciseEffort
{
    public override decimal Met => EnergyBurned.ResistanceTrainingMet;
    public override TimeSpan Time => sets * setTime;
}

/// <summary>Running, cycling and the like: the logged time, with a MET of its own for every exercise.</summary>
public sealed class CardioEffort(TimeSpan time, decimal? met) : ExerciseEffort
{
    public override decimal Met => met ?? TimedExercise.ModerateMet;
    public override TimeSpan Time => time;
}

/// <summary>Stretching: the logged time.</summary>
public sealed class StretchingEffort(TimeSpan time) : ExerciseEffort
{
    /// <summary>The Compendium (2024), code 02101: stretching, mild.</summary>
    public override decimal Met => 2.3m;
    public override TimeSpan Time => time;
}
