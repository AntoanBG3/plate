using FluentAssertions;
using Plate.Core.Training;

namespace Plate.Core.Tests;

/// <summary>The volume of training in kg, and the time of a workout (SPEC 5.14).</summary>
public class TrainingTotalsTests
{
    [Fact]
    public void It_adds_weight_times_repetitions_of_the_working_sets()
    {
        // 72.5 × 8 + 72.5 × 7 + 70 × 8 = 580 + 507.5 + 560; the warm-up of 40 × 10 isn't counted.
        Tonnage.Of([new(40, 10, IsWarmup: true), new(72.5m, 8), new(72.5m, 7), new(70, 8)]).Should().Be(1647.5m);
    }

    [Fact]
    public void Without_added_weight_it_is_zero()
    {
        Tonnage.Of([new(0, 12), new(0, 10)]).Should().Be(0);
        Tonnage.Of([]).Should().Be(0);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(4, 4)]
    [InlineData(48, 4)] // left open for two days
    [InlineData(-1, 0)]
    public void A_workout_left_open_counts_as_four_hours(int hours, int counted)
    {
        var start = new DateTimeOffset(2027, 4, 1, 18, 0, 0, TimeSpan.Zero);
        WorkoutTime.Counted(start, start.AddHours(hours)).Should().Be(TimeSpan.FromHours(counted));
    }
}
