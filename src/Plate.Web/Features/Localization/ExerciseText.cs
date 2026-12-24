using Plate.Core.Domain;
using Plate.Core.Training;

namespace Plate.Web.Features.Localization;

/// <summary>What the catalogue says about an exercise, in the user's language (SPEC 14.12).</summary>
public static class ExerciseText
{
    /// <summary>
    /// The shared library's descriptions are translated like its names, unless an administrator wrote the Bulgarian one; a
    /// user's own stay as typed. One written in a single language shows in both.
    /// </summary>
    public static string? Description(this Localizer L, Exercise exercise) =>
        exercise.OwnerUserId is not null ? exercise.Description
        : Localizer.IsBulgarian && exercise.DescriptionBg is { } bg ? bg
        : exercise.Description is { } text ? L[text] : exercise.DescriptionBg;

    /// <summary>How hard a cardio exercise is, in words.</summary>
    public static string Effort(this Localizer L, decimal met) =>
        met < TimedExercise.ModerateMet ? L["Easy"] : met < 6 ? L["Moderate"] : L["Hard"];

    /// <summary>
    /// The exercise's video. The library doesn't pick one for each exercise, since a chosen video can disappear; without
    /// one it is a search for the English name, which finds the most.
    /// </summary>
    public static (string Url, bool IsSearch) Video(Exercise exercise) => exercise.VideoUrl is { } url
        ? (url, false)
        : ($"https://www.youtube.com/results?search_query={Uri.EscapeDataString(exercise.OwnerUserId is null ? $"{exercise.Name} exercise technique" : exercise.Name)}", true);
}
