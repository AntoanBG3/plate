using Plate.Core.Domain;
using Plate.Core.Training;

namespace Plate.Web.Features.Localization;

/// <summary>How a set reads: "80 × 8", or its time for cardio and stretching, "20 min" and "30 s" (SPEC 14.12).</summary>
public static class SetText
{
    public static string Time(this Localizer L, int seconds, ExerciseCategory category) =>
        category == ExerciseCategory.Cardio ? L["{0} min", TimeValue(seconds, category)] : L["{0} s", seconds];

    /// <summary>The number in the time field: minutes for cardio, seconds for stretching.</summary>
    public static string TimeValue(int seconds, ExerciseCategory category) => ((decimal)seconds / category.SecondsPerUnit()).Kg();

    /// <summary>The least the time field takes: a tenth of a minute, or a second.</summary>
    public static string MinTime(ExerciseCategory category) => category == ExerciseCategory.Cardio ? "0.1" : "1";

    /// <summary>The most it takes, which is what the server allows (<see cref="SetRules.ValidateDuration"/>).</summary>
    public static string MaxTime(ExerciseCategory category) => TimeValue(SetRules.MaxDurationSeconds, category);

    public static string Set(this Localizer L, decimal weightKg, int reps, int? seconds, ExerciseCategory category) =>
        category.IsTimed() ? L.Time(seconds ?? 0, category) : $"{weightKg.Kg()} × {reps}";

    /// <summary>What is planned for each set: "8–12 reps", or the time.</summary>
    public static string Plan(this Localizer L, int repMin, int repMax, int? seconds, ExerciseCategory category) =>
        category.IsTimed() ? L.Time(PlannedSeconds(seconds, category), category) : L["{0}–{1} reps", repMin, repMax];

    /// <summary>The plan's time, or the usual one of its kind when the plan is from before the exercise was timed.</summary>
    public static int PlannedSeconds(int? seconds, ExerciseCategory category) =>
        seconds ?? TimedExercise.PlanFor(category).DurationSeconds ?? 0;

    /// <summary>The seconds from the form's one time field; null when it was left empty.</summary>
    public static int? Seconds(decimal? minutes, int? seconds) =>
        minutes is { } m ? (int)Math.Round(Math.Clamp(m, -1, SetRules.MaxDurationSeconds) * 60, MidpointRounding.AwayFromZero) : seconds;
}
