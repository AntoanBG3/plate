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
    public void No_more_reps_are_suggested_at_the_ceiling_without_assistance()
    {
        var suggestion = Progression.Suggest(new(8, 12, 1, 2.5m, false, IsAssisted: true), [[new(0, 12)]])!;
        suggestion.Sets.Single().Should().Be(new SetTarget(0, 12));
        suggestion.Reason.ToString().Should().NotContain("add a rep");
    }

    [Fact]
    public void Per_hand_volume_counts_the_body_only_once()
    {
        var set = new LoggedSet(10, 10, Load: new(1, 80, DumbbellLoad: DumbbellLoad.PerHand));
        Tonnage.Of([set]).Should().Be(1000);
        EffectiveLoad.For(set).Should().Be(90);
    }

    [Theory]
    [InlineData(12, 15, 8, ProgressionKind.Progress)]
    [InlineData(8, 20, 9, ProgressionKind.Hold)]
    [InlineData(6, 25, 8, ProgressionKind.Deload)]
    public void Decreasing_assistance_keeps_the_easier_sets(int reps, int help, int target, ProgressionKind kind)
    {
        LoggedSet[] ramp = [new(40, 12), new(30, 10), new(20, reps)];
        var suggestion = Progression.Suggest(new(8, 12, 3, 5, true, IsAssisted: true), [ramp, ramp])!;
        suggestion.Kind.Should().Be(kind);
        suggestion.Sets.Should().Equal(new SetTarget(40, 12), new SetTarget(30, 10), new SetTarget(help, target));
    }

    [Fact]
    public void Missing_assisted_sets_at_the_ceiling_call_for_finishing_the_plan()
    {
        var suggestion = Progression.Suggest(new(8, 12, 3, 5, true, IsAssisted: true), [[new(20, 12), new(20, 12)]])!;
        suggestion.Reason.ToString().Should().Contain("2 of 3");
    }

    [Theory]
    [InlineData(13, 6, 17.5, ProgressionKind.Deload)]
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
