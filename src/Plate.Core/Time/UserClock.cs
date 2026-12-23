namespace Plate.Core.Time;

/// <summary>A "day" is the user's own calendar day everywhere in the app, never the UTC date.</summary>
public static class UserClock
{
    /// <summary>The calendar day it is for the user, in their time zone.</summary>
    public static DateOnly Today(DateTimeOffset now, string timeZoneId)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
    }
}
