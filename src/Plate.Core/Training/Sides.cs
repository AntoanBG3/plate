using Plate.Core.Domain;

namespace Plate.Core.Training;

/// <summary>Whether an exercise is done one arm (or leg) at a time, where that is the account's choice (SPEC 5.2).</summary>
public static class Sides
{
    public static bool IsForLegs(Exercise exercise) => exercise.PrimaryMuscle is Muscle.Quads or Muscle.Hamstrings or Muscle.Glutes or Muscle.Calves;

    /// <summary>
    /// A bar takes both hands, and a hold, an assisted machine and bodyweight have rules of their own. A split squat is
    /// one leg at a time by what it is.
    /// </summary>
    public static bool CanChoose(Exercise exercise) =>
        exercise is { IsTimed: false, IsAssisted: false, BodyweightShare: null }
        && exercise.Equipment is not (Equipment.Barbell or Equipment.Bodyweight)
        && !(exercise.IsUnilateral && IsForLegs(exercise));

    public static bool OneAtATime(Exercise exercise, UserExerciseSettings? settings) =>
        CanChoose(exercise) ? settings?.OneSided ?? exercise.IsUnilateral : exercise.IsUnilateral;

    /// <summary>
    /// How the typed weight counts. Done the other way than usual, one arm holds one dumbbell and two arms hold two. For
    /// the legs both hands hold them either way.
    /// </summary>
    public static DumbbellLoad Load(Exercise exercise, UserExerciseSettings? settings)
    {
        if (exercise.Equipment != Equipment.Dumbbell) return DumbbellLoad.Total;
        var oneAtATime = OneAtATime(exercise, settings);
        return oneAtATime == exercise.IsUnilateral || IsForLegs(exercise)
            ? settings?.DumbbellLoad ?? exercise.DumbbellLoad
            : oneAtATime ? DumbbellLoad.Total : DumbbellLoad.PerHand;
    }
}
