using Plate.Core.Text;

namespace Plate.Core.Training;

/// <param name="Seconds">How long a timed set was held (Reps is then 0); null for repetitions.</param>
public record LoggedSet(decimal WeightKg, int Reps, bool IsWarmup = false, int? Seconds = null, decimal? Rpe = null,
    int? RepsRight = null, LoadRules Load = default)
{
    public int WorkingReps => Math.Min(Reps, RepsRight ?? Reps);
}

/// <summary>The rules for one exercise as snapshotted on the session.</summary>
public record ProgressionRules(int RepMin, int RepMax, int WorkingSets, decimal IncrementKg, bool IsBodyweight, bool IsTimed = false, bool IsAssisted = false);

/// <param name="Reps">Repetitions, or seconds in a timed exercise.</param>
public record SetTarget(decimal WeightKg, int Reps);

public enum ProgressionKind
{
    Progress,
    Hold,
    Deload,
}

public record ProgressionSuggestion(ProgressionKind Kind, IReadOnlyList<SetTarget> Sets, LocalText Reason);

/// <summary>
/// Double progression (SPEC 5.1). When the last session's weights rose from set to set, only the sets at the top
/// weight progress, and the lighter ones before them are suggested as they were.
/// </summary>
public static class Progression
{
    /// <summary>What a timed set grows by, and where the suggestion stops growing: longer holds train little more.</summary>
    public const int TimedStepSeconds = 5;
    public const int TimedMaxSeconds = 120;

    /// <param name="recentSessions">This exercise's sets from the most recent previous sessions, newest first. Only the first two are used.</param>
    /// <returns>Null when there is no usable history.</returns>
    public static ProgressionSuggestion? Suggest(ProgressionRules rules, IReadOnlyList<IReadOnlyList<LoggedSet>> recentSessions)
    {
        var workingSets = recentSessions
            .Select(s => s.Where(x => !x.IsWarmup && x.Seconds is not null == rules.IsTimed).ToList())
            .Where(s => s.Count > 0)
            .Take(2)
            .ToList();

        if (workingSets.Count == 0)
        {
            return null;
        }

        if (rules.IsTimed)
        {
            return SuggestTimed(rules, workingSets[0]);
        }

        if (rules.IsAssisted) return Assisted(rules, workingSets);
        var sessions = workingSets.Select(TopWeightSets).ToList();
        var last = sessions[0];
        var lastWeight = last[0].WeightKg;
        var increment = rules.IncrementKg > 0 ? rules.IncrementKg : 2.5m;
        var count = Math.Max(1, rules.WorkingSets);

        // Rising weights (40, 50, 60, 70): the lighter sets were planned, so they count as done and keep their own
        // targets. With more sets than planned, the last ones, so the top weight is always among them.
        var rising = IsRising(workingSets[0]);
        var done = rising ? workingSets[0].Count : last.Count;
        var lighter = rising ? workingSets[0].TakeLast(count).Where(s => s.WeightKg < lastWeight).ToList() : [];
        var topCount = count - lighter.Count;

        // Bodyweight with nothing added: only reps progress, never weight.
        if (rules.IsBodyweight && lastWeight == 0)
        {
            var reps = Enumerable.Range(0, count).Select(i => new SetTarget(0, RepsAt(last, i) + 1)).ToList();
            return new ProgressionSuggestion(ProgressionKind.Hold, reps, new LocalText("Bodyweight: one more rep per set"));
        }

        // Deload only if there is a lower positive load on this increment.
        var deloaded = RoundDown(lastWeight * 0.9m, increment);
        if (deloaded > 0 && sessions.Count == 2
            && sessions[1][0].WeightKg == lastWeight
            && sessions.All(s => s.Any(x => x.WorkingReps < rules.RepMin)))
        {
            return new ProgressionSuggestion(
                ProgressionKind.Deload,
                WithLighter(lighter, Repeat(new SetTarget(deloaded, rules.RepMin), topCount)),
                new LocalText("Under {0} reps twice at {1} kg, deload to {2} kg", rules.RepMin, Kg(lastWeight), Kg(deloaded)));
        }

        // Progress: every planned working set was done, and those at the top weight reached the top of the range.
        if (done >= count && last.All(x => x.WorkingReps >= rules.RepMax))
        {
            var next = RoundNearest(lastWeight + increment, increment);
            return new ProgressionSuggestion(
                ProgressionKind.Progress,
                WithLighter(lighter, Repeat(new SetTarget(next, rules.RepMin), topCount)),
                rising
                    ? new LocalText("Hit {0} at the top weight, +{1} kg", rules.RepMax, Kg(next - lastWeight))
                    : new LocalText("All sets hit {0}, +{1} kg", rules.RepMax, Kg(next - lastWeight)));
        }

        // Hold: same weight, one more rep than last time on each set.
        var held = RoundNearest(lastWeight, increment);
        if (held == 0 && lastWeight > 0) held = lastWeight;
        var targets = Enumerable.Range(0, topCount)
            .Select(i => new SetTarget(held, Math.Min(rules.RepMax, RepsAt(last, i) + 1)))
            .ToList();
        var reason = done < count
            ? new LocalText("Only {0} of {1} sets last time. Hold {2} kg", done, count, Kg(held))
            : rising
                ? new LocalText("Top weight: hold {0} kg, add a rep", Kg(held))
                : new LocalText("Hold {0} kg, add a rep", Kg(held));
        return new ProgressionSuggestion(ProgressionKind.Hold, WithLighter(lighter, targets), reason);
    }

    private static ProgressionSuggestion Assisted(ProgressionRules rules, List<List<LoggedSet>> history)
    {
        // The hardest sets use the least help.
        var help = history[0].Min(s => s.WeightKg);
        var last = history[0].Where(s => s.WeightKg == help).ToList();
        var count = Math.Max(1, rules.WorkingSets);
        var step = rules.IncrementKg > 0 ? rules.IncrementKg : 2.5m;
        if (history.Count == 2 && history.All(sets => sets.Min(s => s.WeightKg) == help &&
            sets.Any(s => s.WeightKg == help && s.WorkingReps < rules.RepMin)))
        {
            var next = Math.Min(SetRules.MaxWeightKg, Math.Max(help + step, Math.Ceiling(help * 1.1m / step) * step));
            return new(ProgressionKind.Deload, Repeat(new(next, rules.RepMin), count),
                new LocalText("Under {0} reps twice, use {1} kg of help", rules.RepMin, Kg(next)));
        }
        if (help > 0 && last.Count >= count && last.All(s => s.WorkingReps >= rules.RepMax))
        {
            var next = Math.Max(0, help - step);
            return new(ProgressionKind.Progress, Repeat(new(next, rules.RepMin), count),
                new LocalText("All sets hit {0}, −{1} kg of help", rules.RepMax, Kg(help - next)));
        }
        return new(ProgressionKind.Hold, Enumerable.Range(0, count)
            .Select(i => new SetTarget(help, Math.Min(rules.RepMax, RepsAt(last, i) + 1))).ToList(),
            new LocalText("Keep {0} kg of help, add a rep", Kg(help)));
    }

    /// <summary>Every set at its own weight, held a little longer, up to <see cref="TimedMaxSeconds"/>.</summary>
    private static ProgressionSuggestion SuggestTimed(ProgressionRules rules, List<LoggedSet> last)
    {
        var targets = Enumerable.Range(0, Math.Max(1, rules.WorkingSets))
            .Select(i => last[Math.Min(i, last.Count - 1)])
            .Select(s => new SetTarget(s.WeightKg, Math.Max(s.Seconds!.Value, Math.Min(TimedMaxSeconds, s.Seconds.Value + TimedStepSeconds))))
            .ToList();
        var planned = Math.Max(1, rules.WorkingSets);
        return new ProgressionSuggestion(ProgressionKind.Hold, targets, last.Any(s => s.Seconds < TimedMaxSeconds)
            ? new LocalText("Hold each set {0} s longer", TimedStepSeconds)
            : last.Count < planned
                ? new LocalText("Only {0} of {1} sets last time. Hold {2} s on each", last.Count, planned, TimedMaxSeconds)
                : new LocalText("All sets held {0} s. Add weight or pick a harder variation", TimedMaxSeconds));
    }

    /// <summary>The sets at the heaviest weight used, in logged order.</summary>
    private static List<LoggedSet> TopWeightSets(List<LoggedSet> working)
    {
        var top = working.Max(s => s.WeightKg);
        return working.Where(s => s.WeightKg == top).ToList();
    }

    /// <summary>The weight went up at least once and never down.</summary>
    private static bool IsRising(List<LoggedSet> working) =>
        working[0].WeightKg < working[^1].WeightKg
        && working.Zip(working.Skip(1)).All(pair => pair.First.WeightKg <= pair.Second.WeightKg);

    /// <summary>The lighter sets as they were, but never above the top weight (a deload can go below them).</summary>
    private static IReadOnlyList<SetTarget> WithLighter(List<LoggedSet> lighter, IReadOnlyList<SetTarget> top) =>
        [.. lighter.Select(s => new SetTarget(Math.Min(s.WeightKg, top[0].WeightKg), s.WorkingReps)), .. top];

    /// <summary>Reps of the i-th set, or of the last set when fewer were logged.</summary>
    private static int RepsAt(List<LoggedSet> sets, int i) => sets[Math.Min(i, sets.Count - 1)].WorkingReps;

    private static IReadOnlyList<SetTarget> Repeat(SetTarget target, int count) =>
        Enumerable.Repeat(target, count).ToList();

    public static decimal RoundNearest(decimal weight, decimal increment) =>
        Math.Round(weight / increment, MidpointRounding.AwayFromZero) * increment;

    public static decimal RoundDown(decimal weight, decimal increment) =>
        Math.Floor(weight / increment) * increment;

    private static string Kg(decimal value) => value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
}
