using Plate.Core.Domain;

namespace Plate.Core.Training;

/// <summary>An exercise as far as its time goes.</summary>
public readonly record struct PlannedExercise(int Sets, int RestSeconds, int? SupersetGroup = null);

/// <summary>About how long a planned workout takes (SPEC 5.17).</summary>
public static class TemplateLength
{
    public const int SecondsPerSet = 45;

    /// <summary>Every set takes 45 s and is followed by its rest. A superset rests once a round, for the longest of its rests.</summary>
    public static int Minutes(IReadOnlyList<PlannedExercise> exercises)
    {
        var seconds = SupersetRules.Group(exercises, e => e.SupersetGroup).Sum(block =>
            Enumerable.Range(0, block.Items.Max(e => e.Sets))
                .Select(round => block.Items.Where(e => e.Sets > round).ToList())
                .Sum(inRound => inRound.Count * SecondsPerSet + inRound.Max(e => e.RestSeconds)));
        return (int)Math.Round(seconds / 60.0, MidpointRounding.AwayFromZero);
    }

    /// <summary>A template's, with the profile's sets and rest where its own fields are empty.</summary>
    public static int Minutes(WorkoutTemplate template, UserProfile profile) =>
        Minutes(template.Exercises.OrderBy(e => e.SortOrder)
            .Select(e => new PlannedExercise(e.WorkingSets ?? profile.DefaultWorkingSets, e.RestSeconds ?? profile.DefaultRestSeconds, e.SupersetGroup))
            .ToList());
}
