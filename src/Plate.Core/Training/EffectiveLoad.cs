using Plate.Core.Domain;

namespace Plate.Core.Training;

public readonly record struct LoadRules(decimal? BodyweightShare = null, decimal? BodyweightKg = null,
    bool IsAssisted = false, DumbbellLoad DumbbellLoad = DumbbellLoad.Total, bool IsUnilateral = false);

public static class EffectiveLoad
{
    public static decimal For(LoggedSet set)
    {
        if (set.Seconds != null || set.Load.BodyweightShare * set.Load.BodyweightKg is not { } body)
            return set.WeightKg;
        return set.Load.IsAssisted ? Math.Max(0, body - set.WeightKg) : body + set.WeightKg;
    }

    public static decimal Volume(LoggedSet set)
    {
        if (set.IsWarmup || set.Seconds != null) return 0;
        var reps = set.Reps + (set.Load.IsUnilateral ? set.RepsRight ?? set.Reps : 0);
        return For(set) * reps * (set.Load.DumbbellLoad == DumbbellLoad.PerHand ? 2 : 1);
    }
}
