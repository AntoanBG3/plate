using FluentAssertions;
using Plate.Core.Domain;
using Plate.Core.Training;

namespace Plate.Core.Tests;

public class SidesTests
{
    private static Exercise Of(Muscle muscle, Equipment equipment, bool oneSided = false, DumbbellLoad load = DumbbellLoad.Total) =>
        new() { PrimaryMuscle = muscle, Equipment = equipment, IsUnilateral = oneSided, DumbbellLoad = load };

    private static UserExerciseSettings Set(bool? oneSided, DumbbellLoad? load = null) => new() { OneSided = oneSided, DumbbellLoad = load };

    [Fact]
    public void An_overhead_extension_is_a_choice_and_holds_one_dumbbell_either_way()
    {
        var extension = Of(Muscle.Triceps, Equipment.Dumbbell);

        Sides.OneAtATime(extension, null).Should().BeFalse();
        Sides.OneAtATime(extension, Set(true)).Should().BeTrue();
        Sides.Load(extension, null).Should().Be(DumbbellLoad.Total);
        Sides.Load(extension, Set(true)).Should().Be(DumbbellLoad.Total);
    }

    [Fact]
    public void The_other_way_than_usual_an_arm_holds_one_dumbbell_and_two_arms_two()
    {
        var raise = Of(Muscle.Shoulders, Equipment.Dumbbell, load: DumbbellLoad.PerHand);
        Sides.Load(raise, Set(null)).Should().Be(DumbbellLoad.PerHand);
        Sides.Load(raise, Set(true)).Should().Be(DumbbellLoad.Total);
        Sides.Load(raise, Set(null, DumbbellLoad.Total)).Should().Be(DumbbellLoad.Total, "counting both together is still a choice");

        var row = Of(Muscle.Back, Equipment.Dumbbell, oneSided: true);
        Sides.Load(row, null).Should().Be(DumbbellLoad.Total);
        Sides.Load(row, Set(false)).Should().Be(DumbbellLoad.PerHand);
    }

    [Fact]
    public void For_the_legs_the_hands_hold_the_same_either_way()
    {
        var deadlift = Of(Muscle.Hamstrings, Equipment.Dumbbell, load: DumbbellLoad.PerHand);
        Sides.Load(deadlift, Set(true)).Should().Be(DumbbellLoad.PerHand);
        Sides.Load(deadlift, Set(true, DumbbellLoad.Total)).Should().Be(DumbbellLoad.Total);
        Sides.Load(Of(Muscle.Quads, Equipment.Machine), Set(true)).Should().Be(DumbbellLoad.Total);
    }

    [Fact]
    public void A_bar_bodyweight_a_hold_help_and_a_split_squat_leave_no_choice()
    {
        Exercise[] fixedWay =
        [
            Of(Muscle.Chest, Equipment.Barbell), Of(Muscle.Abs, Equipment.Bodyweight), Of(Muscle.Quads, Equipment.Dumbbell, oneSided: true),
            new() { Equipment = Equipment.Dumbbell, IsTimed = true }, new() { Equipment = Equipment.Machine, IsAssisted = true, BodyweightShare = 1 },
        ];
        foreach (var exercise in fixedWay)
        {
            Sides.CanChoose(exercise).Should().BeFalse();
            Sides.OneAtATime(exercise, Set(!exercise.IsUnilateral)).Should().Be(exercise.IsUnilateral);
        }

        Sides.CanChoose(Of(Muscle.Back, Equipment.Cable)).Should().BeTrue();
        Sides.CanChoose(Of(Muscle.Back, Equipment.Dumbbell, oneSided: true)).Should().BeTrue();
    }
}
