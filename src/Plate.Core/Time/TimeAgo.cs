using System.Globalization;

namespace Plate.Core.Time;

/// <summary>How long ago something was, in English: the admin area is English only (SPEC 12).</summary>
public static class TimeAgo
{
    /// <summary>
    /// "just now", "5 min ago", "2 h ago", "yesterday", "3 days ago", then the date, with its year when it isn't this one.
    /// Both times are in the reader's zone, whose calendar days decide what was yesterday.
    /// </summary>
    public static string Text(DateTimeOffset at, DateTimeOffset now)
    {
        var passed = now - at;
        if (passed < TimeSpan.FromMinutes(1))
        {
            return "just now";
        }

        if (passed < TimeSpan.FromHours(1))
        {
            return $"{(int)passed.TotalMinutes} min ago";
        }

        if (passed < TimeSpan.FromDays(1))
        {
            return $"{(int)passed.TotalHours} h ago";
        }

        var days = DateOnly.FromDateTime(now.DateTime).DayNumber - DateOnly.FromDateTime(at.DateTime).DayNumber;
        return days switch
        {
            <= 1 => "yesterday",
            < 7 => $"{days} days ago",
            _ => at.ToString(at.Year == now.Year ? "d MMM" : "d MMM yyyy", CultureInfo.InvariantCulture),
        };
    }
}
