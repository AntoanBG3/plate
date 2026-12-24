using FluentAssertions;
using Plate.Core.Domain;

namespace Plate.Core.Tests;

public class ExerciseTests
{
    [Fact]
    public void Secondary_muscles_are_listed_in_the_order_of_the_enum()
    {
        new Exercise { SecondaryMuscles = [Muscle.Glutes, Muscle.Back] }.SecondaryMuscles.Should().Equal(Muscle.Back, Muscle.Glutes);
        new Exercise().SecondaryMuscles.Should().BeEmpty();
    }

    [Fact]
    public void Changing_the_secondary_muscles_keeps_the_rows_that_stay()
    {
        var exercise = new Exercise { SecondaryMuscles = [Muscle.Triceps, Muscle.Shoulders] };
        var shoulders = exercise.MuscleRows.Single(m => m.Muscle == Muscle.Shoulders);

        exercise.SecondaryMuscles = [Muscle.Abs, Muscle.Shoulders, Muscle.Abs];

        exercise.SecondaryMuscles.Should().Equal(Muscle.Shoulders, Muscle.Abs);
        exercise.MuscleRows.Should().Contain(shoulders, "a new row with the same key can't be saved beside the old one");
        exercise.SecondaryMuscles = [];
        exercise.MuscleRows.Should().BeEmpty();
    }
}
