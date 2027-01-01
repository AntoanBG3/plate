namespace Plate.Core.Training;

/// <summary>The volume of training in kg: weight × repetitions, added up over the working sets (SPEC 5.14).</summary>
public static class Tonnage
{
    public static decimal Of(IEnumerable<LoggedSet> sets) => sets.Sum(EffectiveLoad.Volume);
}
