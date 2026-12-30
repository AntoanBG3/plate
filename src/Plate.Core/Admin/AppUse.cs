namespace Plate.Core.Admin;

/// <summary>Something an account did on a day of its own: what it was is not here.</summary>
public enum UseKind
{
    /// <summary>A meal with at least one food in it.</summary>
    Meal,

    /// <summary>A workout with at least one set in it.</summary>
    Workout,

    WeighIn,
}

public record UseEvent(string UserId, DateOnly Day, UseKind Kind);

/// <summary>Seven days of the app's use over all accounts.</summary>
/// <param name="People">Accounts with any of the three.</param>
public record UseWeek(DateOnly From, DateOnly To, int People, int Meals, int Workouts);

public static class AppUse
{
    /// <summary>
    /// The last <paramref name="weeks"/> times seven days, the ones that end today first. Not calendar weeks, so the newest
    /// is as long as the others (SPEC 12).
    /// </summary>
    public static List<UseWeek> Weeks(IEnumerable<UseEvent> events, DateOnly today, int weeks)
    {
        var byWeek = events.Where(e => e.Day <= today).ToLookup(e => (today.DayNumber - e.Day.DayNumber) / 7);
        return [.. Enumerable.Range(0, weeks).Select(n =>
        {
            var week = byWeek[n].ToList();
            return new UseWeek(today.AddDays(-7 * n - 6), today.AddDays(-7 * n), week.Select(e => e.UserId).Distinct().Count(),
                week.Count(e => e.Kind == UseKind.Meal), week.Count(e => e.Kind == UseKind.Workout));
        })];
    }
}
