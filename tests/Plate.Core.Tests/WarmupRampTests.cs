using FluentAssertions;
using Plate.Core.Domain;
using Plate.Core.Training;

namespace Plate.Core.Tests;

public class WarmupRampTests
{
    private static readonly decimal[] Plates = UserProfile.DefaultPlatesKg;

    private static IEnumerable<(decimal, int)> Ramp(decimal working, decimal? bar, decimal[]? plates = null, decimal increment = 2.5m) =>
        WarmupRamp.For(working, bar, plates ?? Plates, increment).Select(r => (r.WeightKg, r.Reps));

    private static SessionExercise Exercise(params decimal[] warmups) => new()
    {
        WeightIncrementKg = 2.5m,
        Sets = [.. warmups.Select((kg, i) => new SetEntry { IsWarmup = true, WeightKg = kg, Reps = 5, SetNumber = i + 1 })],
    };

    [Fact]
    public void A_barbell_starts_with_the_empty_bar_and_builds_to_eighty_percent() =>
        Ramp(100, 20).Should().Equal((20, 10), (40, 5), (60, 3), (80, 2));

    [Theory]
    [InlineData(30)]
    [InlineData(39.5)]
    public void Little_on_the_bar_needs_only_the_bar(decimal working) => Ramp(working, 20).Should().Equal((20, 10));

    [Fact]
    public void A_rung_is_a_load_the_plates_can_make_and_one_that_adds_nothing_is_left_out()
    {
        Ramp(62.5m, 20, [5]).Should().Equal((20, 10), (30, 3), (50, 2));
        Ramp(40, 20).Should().Equal((20, 10), (22.5m, 3), (30, 2));
        Ramp(100, 20, []).Should().Equal((20, 10));
    }

    [Theory]
    [InlineData(20)]
    [InlineData(15)]
    public void Work_done_with_the_bar_or_less_has_no_ramp(decimal working) => Ramp(working, 20).Should().BeEmpty();

    [Fact]
    public void Without_a_bar_it_moves_in_increments()
    {
        Ramp(24, null, increment: 2).Should().Equal((12, 8), (18, 4));
        Ramp(6, null, increment: 2.5m).Should().Equal((2.5m, 8));
        Ramp(2.5m, null, increment: 2.5m).Should().BeEmpty();
        Ramp(0, null).Should().BeEmpty();
    }

    [Fact]
    public void In_a_workout_it_leads_up_to_the_first_suggested_set()
    {
        static ProgressionSuggestion To(params decimal[] kg) => new(ProgressionKind.Hold, [.. kg.Select(k => new SetTarget(k, 8))], "");

        WarmupRamp.For(Exercise(), To(60, 70, 80), 20, Plates).Select(r => r.WeightKg).Should().Equal(20, 22.5m, 35, 47.5m);
        WarmupRamp.For(Exercise(), null, 20, Plates).Should().BeEmpty("there is no working weight");
        WarmupRamp.For(Exercise(), To(0), null, Plates).Should().BeEmpty("bodyweight alone");
        WarmupRamp.For(new SessionExercise { IsTimed = true, WeightIncrementKg = 2.5m }, To(20), null, Plates).Should().BeEmpty();
        WarmupRamp.For(new SessionExercise { IsAssisted = true, WeightIncrementKg = 2.5m }, To(40), null, Plates).Should().BeEmpty("less help is harder");
    }

    [Fact]
    public void What_is_left_is_what_was_not_logged_or_removed()
    {
        var ramp = WarmupRamp.For(100, 20, Plates, 2.5m);
        IEnumerable<decimal> Left(SessionExercise e) => WarmupRamp.Left(ramp, e).Select(r => r.Target.WeightKg);

        Left(Exercise()).Should().Equal(20, 40, 60, 80);
        Left(Exercise(20, 45)).Should().Equal(60, 80);
        Left(Exercise(60)).Should().Equal(20, 40, 80);
        Left(Exercise(20, 20, 20, 20, 20)).Should().BeEmpty();
        var skipped = Exercise(40);
        skipped.WarmupRungsRemoved = 0b0001;
        WarmupRamp.Left(ramp, skipped).Should().Equal(new WarmupRung(2, ramp[2]), new WarmupRung(3, ramp[3]));
    }
}
