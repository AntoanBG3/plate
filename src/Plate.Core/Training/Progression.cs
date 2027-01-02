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

    /// <summary>How much of the load two increments at once may be.</summary>
    public const decimal MaxDoubleStepShare = 0.1m;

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

        var assisted = rules.IsAssisted;
        var sessions = workingSets.Select(sets => TopWeightSets(sets, assisted)).ToList();
        var last = sessions[0];
        var lastWeight = last[0].WeightKg;
        var increment = rules.IncrementKg > 0 ? rules.IncrementKg : 2.5m;
        var count = Math.Max(1, rules.WorkingSets);

        // A rising load means decreasing help on an assisted machine. The easier sets
        // count towards the plan and keep their targets, capped at the new hardest load.
        var rising = IsRising(workingSets[0], assisted);
        var done = rising ? workingSets[0].Count : last.Count;
        var lighter = rising ? workingSets[0].TakeLast(count).Where(s => s.WeightKg != lastWeight).ToList() : [];
        var topCount = count - lighter.Count;

        IReadOnlyList<SetTarget> WithLighter(IReadOnlyList<SetTarget> top) =>
            [.. lighter.Select(s => new SetTarget(assisted ? Math.Max(s.WeightKg, top[0].WeightKg)
                : Math.Min(s.WeightKg, top[0].WeightKg), s.WorkingReps)), .. top];

        var underTwice = sessions.Count == 2 && sessions[1][0].WeightKg == lastWeight
            && sessions.All(s => s.Any(x => x.WorkingReps < rules.RepMin));
        var atCeiling = done >= count && last.All(x => x.WorkingReps >= rules.RepMax);
        if (assisted)
        {
            if (underTwice)
            {
                var minimum = Math.Max(lastWeight + increment, lastWeight * 1.1m);
                var next = Math.Min(SetRules.MaxWeightKg, Math.Ceiling(minimum / increment) * increment);
                return new(ProgressionKind.Deload, WithLighter(Repeat(new(next, rules.RepMin), topCount)),
                    new LocalText("Under {0} reps twice, use {1} kg of help", rules.RepMin, Kg(next)));
            }
            if (atCeiling)
            {
                if (lastWeight == 0)
                    return new(ProgressionKind.Hold, WithLighter(Repeat(new(0, rules.RepMax), topCount)),
                        new LocalText("Reached {0} reps without help", rules.RepMax));
                var next = Math.Max(0, lastWeight - increment);
                return new(ProgressionKind.Progress, WithLighter(Repeat(new(next, rules.RepMin), topCount)),
                    rising ? new LocalText("Hit {0} with the least help, −{1} kg of help", rules.RepMax, Kg(lastWeight - next))
                        : new LocalText("All sets hit {0}, −{1} kg of help", rules.RepMax, Kg(lastWeight - next)));
            }
            var helpTargets = Enumerable.Range(0, topCount)
                .Select(i => new SetTarget(lastWeight, Math.Min(rules.RepMax, RepsAt(last, i) + 1))).ToList();
            return new(ProgressionKind.Hold, WithLighter(helpTargets), done < count
                ? new LocalText("Only {0} of {1} sets last time. Keep {2} kg of help", done, count, Kg(lastWeight))
                : new LocalText("Keep {0} kg of help, add a rep", Kg(lastWeight)));
        }

        // Bodyweight with nothing added: only reps progress, never weight.
        if (rules.IsBodyweight && lastWeight == 0)
        {
            var reps = Enumerable.Range(0, count).Select(i => new SetTarget(0, RepsAt(last, i) + 1)).ToList();
            return new ProgressionSuggestion(ProgressionKind.Hold, reps, new LocalText("Bodyweight: one more rep per set"));
        }

        // Deload only if there is a lower positive load on this increment.
        var deloaded = RoundDown(lastWeight * 0.9m, increment);
        if (deloaded > 0 && underTwice)
        {
            return new ProgressionSuggestion(
                ProgressionKind.Deload,
                WithLighter(Repeat(new SetTarget(deloaded, rules.RepMin), topCount)),
                new LocalText("Under {0} reps twice at {1} kg, deload to {2} kg", rules.RepMin, Kg(lastWeight), Kg(deloaded)));
        }

        // Progress: every planned working set was done, and those at the top weight reached the top of the range.
        if (atCeiling)
        {
            // Two steps when every set was rated easy, unless that is too big a jump for the load.
            var easy = workingSets[0].All(s => s.Rpe <= Effort.Easy) && increment * 2 <= lastWeight * MaxDoubleStepShare;
            var next = RoundNearest(lastWeight + (easy ? 2 : 1) * increment, increment);
            var step = Kg(next - lastWeight);
            return new ProgressionSuggestion(
                ProgressionKind.Progress,
                WithLighter(Repeat(new SetTarget(next, rules.RepMin), topCount)),
                (rising, easy) switch
                {
                    (true, true) => new LocalText("Hit {0} at the top weight with reps to spare, +{1} kg", rules.RepMax, step),
                    (true, false) => new LocalText("Hit {0} at the top weight, +{1} kg", rules.RepMax, step),
                    (false, true) => new LocalText("All sets hit {0} with reps to spare, +{1} kg", rules.RepMax, step),
                    _ => new LocalText("All sets hit {0}, +{1} kg", rules.RepMax, step),
                });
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
        return new ProgressionSuggestion(ProgressionKind.Hold, WithLighter(targets), reason);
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

    private static List<LoggedSet> TopWeightSets(List<LoggedSet> working, bool assisted)
    {
        var top = assisted ? working.Min(s => s.WeightKg) : working.Max(s => s.WeightKg);
        return working.Where(s => s.WeightKg == top).ToList();
    }

    private static bool IsRising(List<LoggedSet> working, bool assisted)
    {
        decimal Load(LoggedSet set) => assisted ? -set.WeightKg : set.WeightKg;
        return Load(working[0]) < Load(working[^1])
            && working.Zip(working.Skip(1)).All(pair => Load(pair.First) <= Load(pair.Second));
    }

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
