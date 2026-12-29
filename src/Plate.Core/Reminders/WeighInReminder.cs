namespace Plate.Core.Reminders;

/// <summary>The days of the week a reminder comes on. Stored as a number, so the values don't change.</summary>
[Flags]
public enum WeekDays
{
    None = 0,
    Monday = 1,
    Tuesday = 2,
    Wednesday = 4,
    Thursday = 8,
    Friday = 16,
    Saturday = 32,
    Sunday = 64,
    All = 127,
}

/// <summary>When the weigh-in reminder comes (SPEC 5.15).</summary>
public static class WeighInReminder
{
    public static readonly TimeOnly DefaultTime = new(7, 30);

    /// <summary>How long after its time a reminder is still sent, for when the app was down then.</summary>
    public static readonly TimeSpan Late = TimeSpan.FromHours(2);

    /// <param name="now">The time on the user's clock.</param>
    /// <param name="lastSentOn">The user's day the last reminder went out.</param>
    public static bool IsDue(TimeOnly time, WeekDays days, DateOnly? lastSentOn, DateTime now)
    {
        var due = DateOnly.FromDateTime(now).ToDateTime(time);
        return days.HasFlag(For(now.DayOfWeek))
            && now >= due
            && now - due < Late
            && lastSentOn != DateOnly.FromDateTime(now);
    }

    public static WeekDays For(DayOfWeek day) => day == DayOfWeek.Sunday ? WeekDays.Sunday : (WeekDays)(1 << ((int)day - 1));
}
