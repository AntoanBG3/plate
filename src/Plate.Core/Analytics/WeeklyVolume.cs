using System.Globalization;
using Plate.Core.Domain;

namespace Plate.Core.Analytics;

/// <summary>A working set and the muscles its exercise trains.</summary>
public record VolumeSet(DateOnly Date, Muscle Primary, IReadOnlyCollection<Muscle> Secondary, bool IsWarmup = false);

/// <summary>A week by ISO 8601: it starts on Monday, and week 1 is the one with the first Thursday of the year.</summary>
public record IsoWeek(int Year, int Week)
{
    /// <summary>The week a day is in. The first days of January can belong to the last week of the year before.</summary>
    public static IsoWeek Of(DateOnly date) =>
        new(ISOWeek.GetYear(date.ToDateTime(TimeOnly.MinValue)), ISOWeek.GetWeekOfYear(date.ToDateTime(TimeOnly.MinValue)));

    /// <summary>The first day of the week.</summary>
    public DateOnly Monday => DateOnly.FromDateTime(ISOWeek.ToDateTime(Year, Week, DayOfWeek.Monday));

    /// <summary>The week before this one.</summary>
    public IsoWeek Previous() => Of(Monday.AddDays(-7));
}

/// <summary>Working sets per muscle per ISO week (SPEC 5.3): 1 for the primary muscle, 0.5 for each secondary.</summary>
public static class WeeklyVolume
{
    /// <summary>Adds up the sets by week and muscle. Warm-ups don't count, and a muscle that wasn't trained is left out.</summary>
    public static Dictionary<IsoWeek, Dictionary<Muscle, decimal>> Calculate(IEnumerable<VolumeSet> sets)
    {
        var result = new Dictionary<IsoWeek, Dictionary<Muscle, decimal>>();
        foreach (var set in sets.Where(s => !s.IsWarmup))
        {
            var week = IsoWeek.Of(set.Date);
            if (!result.TryGetValue(week, out var muscles))
            {
                muscles = [];
                result[week] = muscles;
            }

            Add(muscles, set.Primary, 1m);
            foreach (var secondary in set.Secondary.Where(m => m != set.Primary).Distinct())
            {
                Add(muscles, secondary, 0.5m);
            }
        }

        return result;
    }

    private static void Add(Dictionary<Muscle, decimal> muscles, Muscle muscle, decimal amount) =>
        muscles[muscle] = muscles.GetValueOrDefault(muscle) + amount;
}
