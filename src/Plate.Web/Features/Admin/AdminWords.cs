using Plate.Web.Features.Localization;

namespace Plate.Web.Features.Admin;

/// <summary>The code's names in words, for the admin pages.</summary>
public static class AdminWords
{
    /// <summary>"Workout logging" for WorkoutLogging, "Wrong food, wrong amount" for two flags.</summary>
    public static string Of(Enum value) => value.ToString() switch
    {
        "WontFix" => "Won't fix",
        var name => string.Join(", ", name.Split(", ").Select((part, i) => i == 0 ? Localizer.Humanize(part) : Localizer.Humanize(part).ToLowerInvariant())),
    };

    /// <summary>"Shared food change" for the audit log's shared-food-change.</summary>
    public static string OfAction(string action) =>
        action.Length == 0 ? "" : char.ToUpperInvariant(action[0]) + action[1..].Replace('-', ' ');

    /// <summary>"7 days" for the filters' 7d.</summary>
    public static string Period(string since) => since switch
    {
        "1d" => "1 day",
        "365d" => "1 year",
        _ when since.EndsWith('d') => $"{since[..^1]} days",
        _ => since,
    };
}
