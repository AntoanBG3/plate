namespace Plate.Core.Admin;

/// <summary>One setting of a model task that was changed: its model or its effort.</summary>
public record SettingChange(DateTimeOffset At, string Setting, string From, string To);

/// <summary>A meal or a scan that was saved, and whether it was corrected first.</summary>
public record SavedOutcome(DateTimeOffset At, bool Corrected);

/// <summary>What was saved on one side of a change.</summary>
public record ChangeSide(int Saved, int Corrected)
{
    /// <summary>The share that was corrected; null while there are too few for it to mean anything.</summary>
    public decimal? Rate => Saved >= ModelChanges.MinSaved ? (decimal)Corrected / Saved : null;
}

/// <param name="Parts">What was changed: more than one when nothing was saved between the changes.</param>
/// <param name="Others">The settings of other tasks that changed within the time compared, which can have moved the numbers too.</param>
public record ModelChange(DateTimeOffset At, IReadOnlyList<SettingChange> Parts, ChangeSide Before, ChangeSide After, IReadOnlyList<string> Others);

/// <summary>How often what a model gave was corrected before and after it was changed (SPEC 12, AI).</summary>
public static class ModelChanges
{
    public const int MinSaved = Nutrition.ModelAccuracy.MinRuns;

    public static readonly TimeSpan Side = TimeSpan.FromDays(30);

    /// <summary>
    /// The changes, newest first. A side is at most <see cref="Side"/> long and ends at the change next to it. Changes with
    /// nothing saved between them count as one, and one that was taken back before anything was saved isn't there.
    /// </summary>
    /// <param name="others">Changes of the tasks that work on the same meals, by the name to show.</param>
    public static List<ModelChange> Compare(IEnumerable<SettingChange> changes, IEnumerable<(string Name, SettingChange Change)> others, IReadOnlyCollection<SavedOutcome> saved, DateTimeOffset now)
    {
        var kept = Merge(changes, saved);
        var known = others.GroupBy(o => o.Name).SelectMany(g => Merge(g.Select(o => o.Change), saved).Select(m => (m.At, Name: g.Key))).OrderBy(o => o.At).ToList();
        return [.. kept.Select((change, i) =>
        {
            var from = Later(change.At - Side, i == 0 ? DateTimeOffset.MinValue : kept[i - 1].At);
            var to = Earlier(Earlier(change.At + Side, now), i == kept.Count - 1 ? DateTimeOffset.MaxValue : kept[i + 1].At);
            return new ModelChange(change.At, change.Parts, Count(from, change.At), Count(change.At, to),
                [.. known.Where(o => o.At >= from && o.At < to).Select(o => o.Name).Distinct()]);
        }).Reverse()];

        ChangeSide Count(DateTimeOffset from, DateTimeOffset to)
        {
            var side = saved.Where(s => s.At >= from && s.At < to).ToList();
            return new ChangeSide(side.Count, side.Count(s => s.Corrected));
        }
    }

    /// <summary>The changes oldest first, those with nothing saved between them as one, without what came out as it was.</summary>
    private static List<(DateTimeOffset At, List<SettingChange> Parts)> Merge(IEnumerable<SettingChange> changes, IReadOnlyCollection<SavedOutcome> saved)
    {
        var merged = new List<(DateTimeOffset At, List<SettingChange> Parts)>();
        // The same one picked again is in the audit log too, but changes nothing.
        foreach (var change in changes.Where(c => c.From != c.To).OrderBy(c => c.At))
        {
            if (merged.Count > 0 && !saved.Any(s => s.At >= merged[^1].At && s.At < change.At))
            {
                merged[^1] = (change.At, [.. merged[^1].Parts, change]);
            }
            else
            {
                merged.Add((change.At, [change]));
            }
        }

        // The date is that of what is left: what was taken back doesn't move it.
        return merged.Select(m => m.Parts.GroupBy(p => p.Setting).Select(Net).OfType<SettingChange>().ToList())
            .Where(parts => parts.Count > 0).Select(parts => (parts.Max(p => p.At), parts)).ToList();
    }

    /// <summary>
    /// What the changes of one setting come to, or null when it ended as it began. Going back to a value it had before undoes
    /// everything since, so a to b, b to c and c to b is a to b, on the day of the first.
    /// </summary>
    private static SettingChange? Net(IEnumerable<SettingChange> changes)
    {
        var left = new List<SettingChange>();
        foreach (var change in changes)
        {
            var before = left.FindIndex(c => c.From == change.To);
            if (before >= 0)
            {
                left.RemoveRange(before, left.Count - before);
            }
            else
            {
                left.Add(change);
            }
        }

        return left.Count == 0 ? null : left[^1] with { From = left[0].From };
    }

    private static DateTimeOffset Later(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;

    private static DateTimeOffset Earlier(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;
}
