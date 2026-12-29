namespace Plate.Core.Training;

/// <summary>How long a workout counts as when workouts are added up (SPEC 5.14).</summary>
public static class WorkoutTime
{
    /// <summary>A workout left open is counted as at most this long.</summary>
    public static readonly TimeSpan Longest = TimeSpan.FromHours(4);

    /// <summary>From start to end, up to <see cref="Longest"/> and never below zero.</summary>
    public static TimeSpan Counted(DateTimeOffset start, DateTimeOffset end) =>
        end <= start ? TimeSpan.Zero : end - start > Longest ? Longest : end - start;
}
