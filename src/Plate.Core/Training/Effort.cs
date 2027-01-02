using Plate.Core.Domain;

namespace Plate.Core.Training;

/// <summary>A set's rating (SPEC 5.1, 5.2): RPE 10 is a set with nothing left, and each point below it a rep left in reserve.</summary>
public static class Effort
{
    public const decimal Hardest = 10m;
    public const decimal Easiest = 5m;
    public const decimal Step = 0.5m;

    /// <summary>At this rating or under, a set at the top of the range was easy: three reps or more were left.</summary>
    public const decimal Easy = 7m;

    /// <summary>The repetitions that were left in reserve (RIR).</summary>
    public static decimal InReserve(decimal rpe) => Hardest - rpe;

    /// <summary>A stored rating on the account's scale.</summary>
    public static decimal On(EffortScale scale, decimal rpe) => scale == EffortScale.Rir ? InReserve(rpe) : rpe;
}
