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

    /// <summary>A goal weight nearer than this is as good as reached.</summary>
    public const decimal MinToGoalKg = 1m;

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
        if (TrendWeight.Between(weighIns, today.AddDays(-PaceDays), today) is ({ } before and > 0, { } now))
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
        if (p.DietBreakUntil is not { } until) return;
        RecordBreak(p, today);
        // A page left open past the break's end: the cut restarted the day after it (SPEC 5.9), not today.
        p.CutStartedOn = today > until ? until.AddDays(1) : today;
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
    /// recommendations (SPEC 5.13); going back to the plan of the same morning brings its dates back too.
    /// </summary>
    /// <param name="weightKg">The person's weight now, if known, to tell whether an old goal weight still means something.</param>
    public static void SetGoal(UserProfile p, Goal goal, decimal ratePercentPerWeek, DateOnly today, decimal? weightKg)
    {
        // A diet break that ended before Today was opened is over: the cut has already restarted.
        Sync(p, today);
        var previous = p.Goal;
        var rate = goal == Goal.Maintain ? 0 : ratePercentPerWeek;
        var changed = goal != previous || rate != p.TargetRatePercentPerWeek;
        if (changed && p.GoalChangedOn != today)
        {
            // Leaving a diet break ends it, so there is no going back to a plan that was on one.
            p.GoalBeforeChange = p.DietBreakUntil is null ? previous : null;
            (p.RateBeforeChange, p.GoalChangedOnBefore, p.CutStartedOnBefore) = (p.TargetRatePercentPerWeek, p.GoalChangedOn, p.CutStartedOn);
        }

        if (p.GoalWeightKg is { } goalKg && !KeepsGoalWeight(previous, goal, goalKg, weightKg))
        {
            p.GoalWeightKg = null;
        }

        (p.Goal, p.TargetRatePercentPerWeek) = (goal, rate);
        GoalChanged(p, previous, today);
        if (!changed)
        {
            return;
        }

        if (p.GoalBeforeChange == goal && p.RateBeforeChange == rate)
        {
            (p.GoalChangedOn, p.CutStartedOn) = (p.GoalChangedOnBefore, p.CutStartedOnBefore);
        }
        else
        {
            p.GoalChangedOn = today;
        }
    }

    /// <summary>
    /// The end of the setup is when an account's first plan starts. Until then the profile holds a default, Maintain, that
    /// nobody chose: the first plan counts from this day even when it is the same, and there is no going back to the default.
    /// </summary>
    public static void FirstPlan(UserProfile p, DateOnly today)
    {
        p.GoalChangedOn = today;
        p.GoalBeforeChange = null;
    }

    /// <summary>
    /// Whether a goal weight set earlier still fits a new goal. It belongs to its direction, so one for a cut means nothing on
    /// a bulk. Taken up again after Maintain, whose direction isn't stored, it has to be ahead and not as good as reached.
    /// The Goal page does the same as the goal is chosen (site.js).
    /// </summary>
    public static bool KeepsGoalWeight(Goal previous, Goal goal, decimal goalKg, decimal? weightKg) =>
        goal == previous || goal == Goal.Maintain
        || previous == Goal.Maintain && (weightKg is not { } kg || (goal == Goal.Cut ? kg - goalKg : goalKg - kg) >= MinToGoalKg);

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
