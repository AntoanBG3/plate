using Plate.Core.Analytics;

namespace Plate.Core.Analysis;

/// <summary>What the values of a report are put together by (SPEC 14.10).</summary>
public enum PeriodGrouping
{
    Day,
    Week,
    Month,
}

/// <summary>The days, weeks and months of the calendar. Each is named by its first day.</summary>
public static class PeriodGroupings
{
    /// <summary>The first day of the week (a Monday) or the month a day is in, or the day itself.</summary>
    public static DateOnly StartOf(this PeriodGrouping by, DateOnly day) => by switch
    {
        PeriodGrouping.Week => IsoWeek.Of(day).Monday,
        PeriodGrouping.Month => new DateOnly(day.Year, day.Month, 1),
        _ => day,
    };

    /// <summary>
    /// Every group between two dates, also those with only some of their days in between, so that one without any values
    /// still has its place in a chart.
    /// </summary>
    public static List<DateOnly> Between(this PeriodGrouping by, DateOnly from, DateOnly to)
    {
        var starts = new List<DateOnly>();
        for (var start = by.StartOf(from); start <= to; start = by.Next(start))
        {
            starts.Add(start);
        }

        return starts;
    }

    private static DateOnly Next(this PeriodGrouping by, DateOnly start) => by switch
    {
        PeriodGrouping.Week => start.AddDays(7),
        PeriodGrouping.Month => start.AddMonths(1),
        _ => start.AddDays(1),
    };
}
