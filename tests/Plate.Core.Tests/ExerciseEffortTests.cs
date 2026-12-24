using FluentAssertions;
using Plate.Core.Domain;
using Plate.Core.Training;

namespace Plate.Core.Tests;

/// <summary>The calories of a workout by kind of exercise (SPEC 14.8).</summary>
public class ExerciseEffortTests
{
    private static DoneExercise Strength(int sets) => new(ExerciseCategory.Strength, null, sets, 0);
    private static DoneExercise Cardio(int minutes, decimal? met = 8.5m) => new(ExerciseCategory.Cardio, met, 1, minutes * 60);
    private static DoneExercise Stretching(int seconds) => new(ExerciseCategory.Stretching, null, 2, seconds);

    [Fact]
    public void Every_kind_has_its_own_MET_and_time()
    {
        var setTime = TimeSpan.FromMinutes(3);

        // 3.5 × 80 × 4 sets of 3 min; 8.5 × 80 × 30 min; 2.3 × 80 × 90 s
        ICalorieCalculator strength = ExerciseEffort.Of(Strength(4), setTime);
        ICalorieCalculator cardio = ExerciseEffort.Of(Cardio(30), setTime);
        ICalorieCalculator stretching = ExerciseEffort.Of(Stretching(90), setTime);

        strength.Kcal(80).Should().BeApproximately(56, 0.001m);
        cardio.Kcal(80).Should().BeApproximately(340, 0.001m);
        stretching.Kcal(80).Should().BeApproximately(4.6m, 0.001m);
    }

    [Fact]
    public void Cardio_without_a_MET_of_its_own_counts_as_moderate() =>
        ExerciseEffort.Of(Cardio(60, met: null), TimeSpan.Zero).Kcal(80).Should().Be(400);

    [Fact]
    public void A_strength_workout_counts_from_start_to_end()
    {
        // The same as before there were kinds: 3.5 × 80.70 × 58 / 60 = 273.04
        var burned = EnergyBurned.Of(80.70m, TimeSpan.FromMinutes(58), [Strength(3), Strength(4)]);

        burned.Kcal.Should().Be(273).And.Be(EnergyBurned.Kcal(80.70m, TimeSpan.FromMinutes(58)));
        burned.PerExercise.Should().Equal(117, 156); // 3/7 and 4/7 of it
    }

    [Fact]
    public void Dividing_the_time_does_not_turn_a_half_down() =>
        // 3.5 × 90 × 1 h = 315, divided in sevenths; 3.5 × 81 × 1 h = 283.5
        EnergyBurned.Of(81, TimeSpan.FromHours(1), [Strength(3), Strength(4)]).Kcal.Should().Be(284);

    [Fact]
    public void Strength_gets_the_time_the_timed_exercises_leave()
    {
        // 60 min with a 20 min run: 3.5 × 80 × 40/60 = 186.67 and 8.5 × 80 × 20/60 = 226.67
        var burned = EnergyBurned.Of(80, TimeSpan.FromHours(1), [Strength(5), Cardio(20)]);

        burned.PerExercise.Should().Equal(187, 227);
        burned.Kcal.Should().Be(413);
    }

    [Fact]
    public void Cardio_alone_counts_only_its_own_time() =>
        EnergyBurned.Of(80, TimeSpan.FromHours(3), [Cardio(20)]).Kcal.Should().Be(227);

    [Fact]
    public void Time_logged_after_the_fact_counts_in_full()
    {
        // A run typed in when the workout has been open for a minute; nothing is left for the squats.
        var burned = EnergyBurned.Of(80, TimeSpan.FromMinutes(1), [Cardio(30), Strength(1)]);

        burned.PerExercise.Should().Equal(340, 0);
    }

    [Fact]
    public void A_workout_left_open_counts_as_four_hours() =>
        EnergyBurned.Of(80, TimeSpan.FromHours(15), [Strength(5)]).Kcal.Should().Be(1120);

    [Fact]
    public void A_workout_with_nothing_logged_counts_as_strength()
    {
        EnergyBurned.Of(80, TimeSpan.FromMinutes(30), []).Kcal.Should().Be(140);
        EnergyBurned.Of(80, TimeSpan.FromMinutes(30), [Cardio(0) with { Sets = 0 }]).Should().BeEquivalentTo(new BurnedEnergy(140, [0]));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(0, false)]
    [InlineData(-60, false)]
    [InlineData(1, true)]
    [InlineData(36000, true)]
    [InlineData(36001, false)]
    public void A_time_is_a_second_to_ten_hours(int? seconds, bool valid) =>
        (SetRules.ValidateDuration(seconds) is null).Should().Be(valid);

    [Fact]
    public void Each_kind_starts_from_its_own_plan()
    {
        TimedExercise.PlanFor(ExerciseCategory.Strength).Should().Be(new ExercisePlan(null, null, null));
        TimedExercise.PlanFor(ExerciseCategory.Cardio).DurationSeconds.Should().Be(1200);
        TimedExercise.PlanFor(ExerciseCategory.Stretching).DurationSeconds.Should().Be(30);
        Enum.GetValues<ExerciseCategory>().Where(c => c.IsTimed()).Should().Equal(ExerciseCategory.Cardio, ExerciseCategory.Stretching);
    }
}
