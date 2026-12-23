using Plate.Core.Domain;

namespace Plate.Core.Nutrition;

/// <summary>What a check during a cut found.</summary>
public enum CutCheckKind
{
    /// <summary>Losing more than 1% a week and more than 1.5 times the target rate.</summary>
    TooFast,

    /// <summary>The weekly protein average is under the minimum.</summary>
    ProteinLow,

    /// <summary>12 weeks into a cut: offer a diet break.</summary>
    BreakOffer,
}

/// <param name="LossPercentPerWeek">For <see cref="CutCheckKind.TooFast"/>.</param>
/// <param name="ProteinG">For <see cref="CutCheckKind.ProteinLow"/>: the weekly average.</param>
/// <param name="ProteinMinG">For <see cref="CutCheckKind.ProteinLow"/>: the minimum it is under.</param>
public record CutCheckIn(CutCheckKind Kind, decimal? LossPercentPerWeek = null, decimal? ProteinG = null, int? ProteinMinG = null);

/// <summary>Check-ins during a cut and the diet break that pauses it (SPEC 5.9).</summary>
public static class CutCheck
{
    public const decimal FastLossPercentPerWeek = 1.0m;
    public const decimal FastLossTimesTarget = 1.5m;
    public const int PaceDays = 14;
    public const int BreakAfterDays = 84;
    public const int BreakDays = 14;
    public const int DismissDays = 7;

    /// <summary>Whether the day is in a diet break: the target is then the daily need, without a deficit.</summary>
    public static bool OnBreak(UserProfile p, DateOnly today) =>
        p.Goal == Goal.Cut && p.DietBreakUntil is { } until && today <= until;

    /// <summary>The last day of a break that starts today.</summary>
    public static DateOnly BreakUntil(DateOnly today) => today.AddDays(BreakDays - 1);

    /// <summary>The last day a dismissal made today hides check-ins.</summary>
    public static DateOnly DismissedUntil(DateOnly today) => today.AddDays(DismissDays - 1);

    /// <summary>The checks to show today: a pace over the last 14 days that is too fast, too little protein, and 12 weeks without a break.</summary>
    public static IReadOnlyList<CutCheckIn> For(UserProfile p, DateOnly today, IReadOnlyList<WeighIn> weighIns, WeekSummary? week, MacroTarget? targets)
    {
        if (p.Goal != Goal.Cut || OnBreak(p, today) || p.CutCheckDismissedUntil is { } hidden && today <= hidden)
        {
            return [];
        }

        var checks = new List<CutCheckIn>();
        if (TrendWeight.On(weighIns, today) is { } now && TrendWeight.On(weighIns, today.AddDays(-PaceDays)) is { } before && before > 0)
        {
            var lossPerWeek = (before - now) / before * 100m / (PaceDays / 7m);
            if (lossPerWeek > FastLossPercentPerWeek && lossPerWeek > FastLossTimesTarget * p.TargetRatePercentPerWeek)
            {
                checks.Add(new CutCheckIn(CutCheckKind.TooFast, LossPercentPerWeek: Math.Round(lossPerWeek, 1)));
            }
        }

        if (week is not null && targets is not null && week.ProteinG < targets.ProteinMinG)
        {
            checks.Add(new CutCheckIn(CutCheckKind.ProteinLow, ProteinG: week.ProteinG, ProteinMinG: targets.ProteinMinG));
        }

        if (p.CutStartedOn is { } started && today.DayNumber - started.DayNumber >= BreakAfterDays)
        {
            checks.Add(new CutCheckIn(CutCheckKind.BreakOffer));
        }

        return checks;
    }

    /// <summary>
    /// The day since which the plan has been the same: the last change of the goal or its pace, or the start of the cut,
    /// which begins again after a diet break. <see cref="Sync"/> stores that restart only once Today is opened, so a break
    /// that has ended is counted here as well. Null when none of these is known.
    /// </summary>
    public static DateOnly? PlanSince(UserProfile p, DateOnly today)
    {
        var cutSince = p.Goal == Goal.Cut && p.DietBreakUntil is { } until && today > until ? until.AddDays(1) : p.CutStartedOn;
        return new[] { p.GoalChangedOn, cutSince }.Max();
    }

    /// <summary>
    /// Keeps the cut dates current: a cut without a start date starts today, and the day after a break ends the cut
    /// restarts. Returns whether anything changed.
    /// </summary>
    public static bool Sync(UserProfile p, DateOnly today)
    {
        if (p.Goal != Goal.Cut)
        {
            return false;
        }

        if (p.DietBreakUntil is { } until && today > until)
        {
            RecordBreak(p, until.AddDays(1));
            p.CutStartedOn = until.AddDays(1);
            return true;
        }

        if (p.CutStartedOn is null)
        {
            p.CutStartedOn = today;
            return true;
        }

        return false;
    }

    /// <summary>Starts a break of <see cref="BreakDays"/> days today; does nothing during one.</summary>
    public static void StartBreak(UserProfile p, DateOnly today)
    {
        if (OnBreak(p, today)) return;
        RecordBreak(p, today);
        p.DietBreakUntil = BreakUntil(today);
    }

    /// <summary>Ends the break early: the cut starts again today.</summary>
    public static void EndBreak(UserProfile p, DateOnly today)
    {
        if (p.DietBreakUntil is null) return;
        RecordBreak(p, today);
        p.CutStartedOn = today;
    }

    /// <summary>Whether the current or the last break has a day in this period, whose average would then not show the cut.</summary>
    public static bool BreakOverlaps(UserProfile p, DateOnly first, DateOnly last) =>
        (p.DietBreakUntil is { } until && until >= first && until.AddDays(1 - BreakDays) <= last)
        || (p.LastDietBreakStartedOn <= last && p.LastDietBreakEndedOn >= first);

    private static void RecordBreak(UserProfile p, DateOnly resumed)
    {
        if (p.DietBreakUntil is not { } until) return;
        var start = until.AddDays(1 - BreakDays);
        var end = resumed <= until ? resumed.AddDays(-1) : until;
        if (end >= start)
        {
            (p.LastDietBreakStartedOn, p.LastDietBreakEndedOn) = (start, end);
        }
        p.DietBreakUntil = null;
    }

    /// <summary>
    /// Sets the goal and its pace, with the dates that follow from them. The day of a change is kept for the
    /// recommendations (SPEC 14.7).
    /// </summary>
    public static void SetGoal(UserProfile p, Goal goal, decimal ratePercentPerWeek, DateOnly today)
    {
        var previous = p.Goal;
        var rate = goal == Goal.Maintain ? 0 : ratePercentPerWeek;
        if (goal != previous || rate != p.TargetRatePercentPerWeek)
        {
            p.GoalChangedOn = today;
        }

        (p.Goal, p.TargetRatePercentPerWeek) = (goal, rate);
        GoalChanged(p, previous, today);
    }

    /// <summary>After a goal change: a new cut starts today; leaving a cut clears its dates.</summary>
    public static void GoalChanged(UserProfile p, Goal previous, DateOnly today)
    {
        if (p.Goal != Goal.Cut)
        {
            RecordBreak(p, today);
            p.CutStartedOn = null;
        }
        else if (previous != Goal.Cut || p.CutStartedOn is null)
        {
            p.CutStartedOn = today;
        }
    }
}
