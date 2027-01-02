using FluentAssertions;
using Plate.Core.Analytics;
using Plate.Core.Domain;
using Plate.Core.Training;

namespace Plate.Core.Tests;

public class LoadTests
{
    [Fact]
    public void Effective_weight_uses_the_snapshot_and_falls_back_to_added_weight()
    {
        var pull = new LoggedSet(0, 1, Load: new(1, 80));
        OneRepMax.Best([pull]).Should().Be(80);
        OneRepMax.Best([pull with { WeightKg = 10 }]).Should().Be(90);
        Tonnage.Of([pull with { WeightKg = 10, Load = new(1, null) }]).Should().Be(10);
        Tonnage.Of([pull with { Load = new(.64m, 80) }]).Should().Be(51.2m);
        Tonnage.Of([pull with { WeightKg = 20, Load = new(1, 80, true) }]).Should().Be(60);
        Tonnage.Of([pull with { WeightKg = 90, Load = new(1, 80, true) }]).Should().Be(0);
        Tonnage.Of([pull with { WeightKg = 20, Load = new(1, null, true) }]).Should().Be(20);
        Tonnage.Of([pull with { Seconds = 20, Reps = 0 }]).Should().Be(0);
    }

    [Fact]
    public void Per_hand_changes_volume_only_and_both_sides_count()
    {
        var set = new LoggedSet(12, 10, Load: new(DumbbellLoad: DumbbellLoad.PerHand));
        Tonnage.Of([set]).Should().Be(240);
        Tonnage.Of([set with { Load = default }]).Should().Be(120);
        OneRepMax.Best([set]).Should().Be(OneRepMax.Estimate(12, 10));
        var row = new LoggedSet(12, 12, RepsRight: 8, Load: new(IsUnilateral: true));
        Tonnage.Of([row]).Should().Be(240);
        Tonnage.Of([row with { RepsRight = null }]).Should().Be(288);
        Progression.Suggest(new(8, 12, 1, 2, false), [[row]])!.Sets.Single().Reps.Should().Be(9);
    }

    [Fact]
    public void Per_hand_volume_counts_the_body_only_once()
    {
        var set = new LoggedSet(10, 10, Load: new(1, 80, DumbbellLoad: DumbbellLoad.PerHand));
        Tonnage.Of([set]).Should().Be(1000);
        EffectiveLoad.For(set).Should().Be(90);
    }

    [Theory]
    [InlineData(20, 12, 17.5, ProgressionKind.Progress)]
    [InlineData(1, 12, 0, ProgressionKind.Progress)]
    [InlineData(20, 9, 20, ProgressionKind.Hold)]
    [InlineData(20, 6, 22.5, ProgressionKind.Deload)]
    public void Assistance_goes_down_as_strength_improves(decimal kg, int reps, decimal expected, ProgressionKind kind)
    {
        var set = new LoggedSet(kg, reps);
        var suggestion = Progression.Suggest(new(8, 12, 1, 2.5m, false, IsAssisted: true), [[set], [set]])!;
        suggestion.Kind.Should().Be(kind);
        suggestion.Sets.Single().WeightKg.Should().Be(expected);
    }
}
