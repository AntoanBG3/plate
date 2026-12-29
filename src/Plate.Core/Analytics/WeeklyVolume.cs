using System.Globalization;
using Plate.Core.Domain;

namespace Plate.Core.Analytics;

/// <summary>A working set and the muscles its exercise trains.</summary>
public record VolumeSet(DateOnly Date, Muscle Primary, IReadOnlyCollection<Muscle> Secondary, bool IsWarmup = false);

public record IsoWeek(int Year, int Week)
{
    public static IsoWeek Of(DateOnly date) =>
        new(ISOWeek.GetYear(date.ToDateTime(TimeOnly.MinValue)), ISOWeek.GetWeekOfYear(date.ToDateTime(TimeOnly.MinValue)));

    public DateOnly Monday => DateOnly.FromDateTime(ISOWeek.ToDateTime(Year, Week, DayOfWeek.Monday));

    public IsoWeek Previous() => Of(Monday.AddDays(-7));
}

/// <summary>Working sets per muscle per ISO week (SPEC 5.3): 1 for the primary muscle, 0.5 for each secondary.</summary>
public static class WeeklyVolume
{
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

    /// <summary>
    /// The average a week for each muscle over the last <paramref name="weeks"/> weeks, today included. Someone who began
    /// later in them is averaged over the weeks since. Null without a working set.
    /// </summary>
    public static IReadOnlyDictionary<Muscle, decimal>? PerWeek(IEnumerable<VolumeSet> sets, DateOnly today, int weeks)
    {
        var recent = sets.Where(s => !s.IsWarmup && s.Date > today.AddDays(-7 * weeks) && s.Date <= today).ToList();
        if (recent.Count == 0)
        {
            return null;
        }

        // The weeks up to yesterday, a begun one counted whole: today isn't over, so two weeks after the first workout are two.
        var trained = Math.Max(1, (today.DayNumber - recent.Min(s => s.Date).DayNumber + 6) / 7);
        return Calculate(recent).Values.SelectMany(week => week).GroupBy(m => m.Key).ToDictionary(g => g.Key, g => g.Sum(m => m.Value) / trained);
    }

    private static void Add(Dictionary<Muscle, decimal> muscles, Muscle muscle, decimal amount) =>
        muscles[muscle] = muscles.GetValueOrDefault(muscle) + amount;
}
