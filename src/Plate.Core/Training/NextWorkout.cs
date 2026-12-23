namespace Plate.Core.Training;

/// <summary>A template and its place in the user's list.</summary>
public record TemplateOrder(int TemplateId, int SortOrder);

/// <summary>A finished workout by a template, on the day it was started.</summary>
public record CompletedTemplateSession(int TemplateId, DateOnly LocalDate);

/// <summary>Which workout to suggest next (SPEC 7, Today).</summary>
public static class NextWorkout
{
    public const int WeekdayWindowDays = 84;
    public const int WeekdayRecentSessions = 4;
    public const int MinWeekdayOccurrences = 2;

    /// <summary>
    /// The template after the last completed one, in sort order, wrapping around.
    /// With no completed template (or one that is no longer in the list), the first template.
    /// </summary>
    public static int? Pick(IReadOnlyList<TemplateOrder> templates, int? lastCompletedTemplateId)
    {
        if (templates.Count == 0)
        {
            return null;
        }

        var ordered = templates.OrderBy(t => t.SortOrder).ThenBy(t => t.TemplateId).ToList();
        var index = lastCompletedTemplateId is null
            ? -1
            : ordered.FindIndex(t => t.TemplateId == lastCompletedTemplateId);

        return ordered[(index + 1) % ordered.Count].TemplateId;
    }

    /// <summary>
    /// Suggests the template for <paramref name="today"/>. When the user consistently does one active template on this
    /// day of the week (at least 2 of the last 4 sessions on this weekday within 12 weeks, strictly more than half)
    /// and has not already completed it today, suggests that template. Otherwise falls back to sort-order rotation.
    /// </summary>
    public static int? Pick(
        IReadOnlyList<TemplateOrder> templates,
        int? lastCompletedTemplateId,
        DateOnly today,
        IReadOnlyList<CompletedTemplateSession> history)
    {
        if (templates.Count == 0)
        {
            return null;
        }

        var activeIds = templates.Select(t => t.TemplateId).ToHashSet();
        var doneToday = history
            .Where(s => s.LocalDate == today && activeIds.Contains(s.TemplateId))
            .Select(s => s.TemplateId)
            .ToHashSet();

        var earliest = today.AddDays(-WeekdayWindowDays);
        var sameWeekday = history
            .Where(s => s.LocalDate < today
                && s.LocalDate >= earliest
                && s.LocalDate.DayOfWeek == today.DayOfWeek
                && activeIds.Contains(s.TemplateId))
            .OrderByDescending(s => s.LocalDate)
            .Take(WeekdayRecentSessions)
            .ToList();

        if (sameWeekday.Count >= MinWeekdayOccurrences)
        {
            var top = sameWeekday
                .GroupBy(s => s.TemplateId)
                .Select(g => (TemplateId: g.Key, Count: g.Count()))
                .OrderByDescending(g => g.Count)
                .First();

            if (top.Count >= MinWeekdayOccurrences && top.Count * 2 > sameWeekday.Count && !doneToday.Contains(top.TemplateId))
            {
                return top.TemplateId;
            }
        }

        return Pick(templates, lastCompletedTemplateId);
    }
}
