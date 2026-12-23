using Plate.Core.Domain;

namespace Plate.Core.Nutrition;

/// <summary>
/// What each activity level means, shown in Settings and given to the setup chat's model (SPEC 7, 6.4).
/// From NASEM 2023 table 7-1, which defines each level as activity on top of daily living (about 30 minutes of walking):
/// low active adds 60 to 80 minutes of brisk walking a day, active about two hours including some vigorous activity,
/// very active more than two hours of vigorous activity. The step counts are a rough conversion.
/// </summary>
public static class ActivityLevels
{
    /// <summary>What a level means in everyday words, in English; the page translates it.</summary>
    public static string Description(ActivityLevel level) => level switch
    {
        ActivityLevel.Inactive => "Desk job, up to ~8,000 steps a day.",
        ActivityLevel.LowActive => "Daily life plus ~1 hour of brisk walking (~11,000–14,000 steps).",
        ActivityLevel.Active => "About 2 hours of daily activity or sport, or an active job on your feet.",
        ActivityLevel.VeryActive => "Over 2 hours of hard activity or sport, or heavy manual work plus training.",
        _ => throw new ArgumentOutOfRangeException(nameof(level)),
    };

    public static string Note => "Lifting 3 to 4 times a week counts for about half a level; add it to your walking. Used only until about three weeks of logs give an adaptive estimate.";
}
