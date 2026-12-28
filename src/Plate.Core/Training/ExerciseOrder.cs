using Plate.Core.Domain;

namespace Plate.Core.Training;

public static class ExerciseOrder
{
    /// <summary>
    /// The library as the swap picker lists it: the same primary muscle first, then the rest grouped by muscle; each by
    /// name. The current exercise stays in, so the list is as long as the one for adding.
    /// </summary>
    public static IReadOnlyList<Exercise> ForSwap(IEnumerable<Exercise> exercises, Exercise current) =>
        exercises
            .OrderBy(e => e.PrimaryMuscle == current.PrimaryMuscle ? 0 : 1)
            .ThenBy(e => e.PrimaryMuscle)
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
}
