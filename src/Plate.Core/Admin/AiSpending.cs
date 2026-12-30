using Plate.Core.Text;

namespace Plate.Core.Admin;

/// <summary>One call to a model, as the spending figures see it.</summary>
/// <param name="Day">The day it was made, in the reader's time zone.</param>
/// <param name="Cost">US dollars; 0 when none was reported.</param>
public record AiSpend(DateOnly Day, string Task, string? Model, decimal Cost, bool Failed);

/// <param name="Name">The task or the model.</param>
/// <param name="Calls">This month's, <paramref name="Failed"/> among them.</param>
/// <param name="CostBefore">The whole of last month's.</param>
public record AiSpendLine(string Name, int Calls, int Failed, decimal Cost, decimal CostBefore);

/// <summary>This month's spending on models against last month's (SPEC 12).</summary>
/// <param name="Month">The first day of this month.</param>
/// <param name="CostBeforeByNow">Last month's up to the same day, so that a month under way is compared with as many days.</param>
public record AiSpending(DateOnly Month, decimal Cost, decimal CostBefore, decimal CostBeforeByNow, IReadOnlyList<AiSpendLine> ByTask, IReadOnlyList<AiSpendLine> ByModel)
{
    public const string UnknownModel = "unknown";

    public DateOnly MonthBefore => Month.AddMonths(-1);

    /// <summary>The first day whose calls count: the first of last month.</summary>
    public static DateOnly From(DateOnly today) => new DateOnly(today.Year, today.Month, 1).AddMonths(-1);

    public static AiSpending Of(IEnumerable<AiSpend> calls, DateOnly today)
    {
        var month = new DateOnly(today.Year, today.Month, 1);
        var counted = calls.Where(c => c.Day >= From(today) && c.Day <= today).ToList();
        var before = counted.Where(c => c.Day < month).ToList();
        return new AiSpending(month, counted.Where(c => c.Day >= month).Sum(c => c.Cost), before.Sum(c => c.Cost), before.Where(c => c.Day.Day <= today.Day).Sum(c => c.Cost),
            Lines(counted, month, c => c.Task), Lines(counted, month, c => c.Model is { } model ? ModelId.WithoutDate(model) : UnknownModel));
    }

    private static List<AiSpendLine> Lines(List<AiSpend> calls, DateOnly month, Func<AiSpend, string> name) =>
        [.. calls.GroupBy(name)
            .Select(g => new AiSpendLine(g.Key, g.Count(c => c.Day >= month), g.Count(c => c.Day >= month && c.Failed),
                g.Where(c => c.Day >= month).Sum(c => c.Cost), g.Where(c => c.Day < month).Sum(c => c.Cost)))
            .OrderByDescending(l => l.Cost).ThenByDescending(l => l.CostBefore).ThenBy(l => l.Name, StringComparer.Ordinal)];
}
