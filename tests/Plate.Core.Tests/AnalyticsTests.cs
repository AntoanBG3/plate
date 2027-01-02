using FluentAssertions;
using Plate.Core.Analytics;
using Plate.Core.Domain;
using Plate.Core.Training;

namespace Plate.Core.Tests;

public class OneRepMaxTests
{
    [Theory]
    [InlineData(100, 1, 100)]
    [InlineData(100, 10, 133.333)]
    [InlineData(80, 12, 112)]
    [InlineData(60, 5, 70)]
    public void Uses_the_Epley_formula(decimal weight, int reps, decimal expected) =>
        OneRepMax.Estimate(weight, reps)!.Value.Should().BeApproximately(expected, 0.001m);

    [Theory]
    [InlineData(100, 0)]
    [InlineData(100, 13)]
    [InlineData(0, 5)]
    public void Ignores_sets_outside_one_to_twelve_reps_or_without_weight(decimal weight, int reps) =>
        OneRepMax.Estimate(weight, reps).Should().BeNull();

    [Fact]
    public void Best_of_a_session_skips_warmups_and_high_rep_sets()
    {
        var sets = new List<LoggedSet>
        {
            new(120, 3, IsWarmup: true),
            new(80, 10),   // 106.67
            new(85, 8),    // 107.67
            new(60, 20),   // ignored
        };

        OneRepMax.Best(sets)!.Value.Should().BeApproximately(107.667m, 0.001m);
        OneRepMax.Best([new LoggedSet(50, 15)]).Should().BeNull();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(12)]
    public void A_set_with_nothing_left_is_worth_what_an_unrated_one_is(int reps) =>
        OneRepMax.Estimate(100, reps, 10).Should().Be(OneRepMax.Estimate(100, reps));

    [Theory]
    [InlineData(5, 8, 7)]
    [InlineData(1, 9, 2)]
    [InlineData(8, 6, 12)]
    public void Reps_left_in_reserve_count_as_done(int reps, decimal rpe, int same) =>
        OneRepMax.Estimate(100, reps, rpe).Should().Be(OneRepMax.Estimate(100, same));

    [Fact]
    public void A_half_point_is_half_a_rep() =>
        OneRepMax.Estimate(90, 5, 8.5m).Should().BeApproximately(90 * (1 + 6.5m / 30), 0.0001m);

    [Theory]
    [InlineData(8, 5.5)]
    [InlineData(12, 9.5)]
    public void A_rating_counts_up_to_twelve_reps(int reps, decimal rpe) =>
        OneRepMax.Estimate(100, reps, rpe).Should().Be(OneRepMax.Estimate(100, 12));

    [Fact]
    public void One_more_rep_at_the_same_rating_never_lowers_the_estimate()
    {
        for (var rpe = Effort.Easiest; rpe <= Effort.Hardest; rpe += Effort.Step)
        {
            Enumerable.Range(1, 12).Select(reps => OneRepMax.Estimate(100, reps, rpe)!.Value).Should().BeInAscendingOrder($"at {rpe}");
        }
    }

    [Fact]
    public void The_best_set_is_the_best_with_its_rating() =>
        OneRepMax.Best([new LoggedSet(100, 5, Rpe: 10), new LoggedSet(95, 5, Rpe: 7)])!.Value.Should().BeApproximately(95 * (1 + 8 / 30m), 0.0001m);
}

public class LoadTableTests
{
    [Fact]
    public void Lists_eight_shares_with_the_reps_the_estimate_allows() =>
        LoadTable.For(100, 2.5m).Should().Equal(
            new LoadRow(95, 95, 1), new LoadRow(90, 90, 3), new LoadRow(85, 85, 5), new LoadRow(80, 80, 7),
            new LoadRow(75, 75, 10), new LoadRow(70, 70, 12), new LoadRow(65, 65, 16), new LoadRow(60, 60, 20));

    [Fact]
    public void Each_weight_is_one_the_plates_can_make_and_gives_back_the_estimate_it_came_from()
    {
        var rows = LoadTable.For(112.4m, 2.5m);

        rows.Should().OnlyContain(r => r.WeightKg % 2.5m == 0);
        rows.Where(r => r.Reps > 1).Should().OnlyContain(r => r.WeightKg * (1 + r.Reps / 30m) <= 112.4m && r.WeightKg * (1 + (r.Reps + 1) / 30m) > 112.4m);
        LoadTable.For(70, 2.5m).Should().Contain(new LoadRow(85, 60, 5), "60 kg for 5 is what estimates 70 kg");
    }

    [Fact]
    public void A_light_lift_lists_each_weight_once_and_none_above_its_estimate()
    {
        LoadTable.For(8, 5).Should().Equal(new LoadRow(90, 5, 18));
        LoadTable.For(2, 5).Should().BeEmpty();
        LoadTable.For(0, 2.5m).Should().BeEmpty();
    }
}

public class EffortTests
{
    [Theory]
    [InlineData(10, 0)]
    [InlineData(8.5, 1.5)]
    [InlineData(5, 5)]
    public void A_rating_reads_as_RPE_or_as_the_reps_left(decimal rpe, decimal rir)
    {
        Effort.On(EffortScale.Rpe, rpe).Should().Be(rpe);
        Effort.On(EffortScale.Rir, rpe).Should().Be(rir);
        Effort.InReserve(Effort.InReserve(rpe)).Should().Be(rpe, "the scales mirror each other");
    }
}

public class WeeklyVolumeTests
{
    [Fact]
    public void Counts_primary_as_one_and_each_secondary_as_a_half()
    {
        var day = new DateOnly(2026, 9, 30);
        var sets = new[]
        {
            new VolumeSet(day, Muscle.Chest, [Muscle.Triceps, Muscle.Shoulders]),
            new VolumeSet(day, Muscle.Chest, [Muscle.Triceps, Muscle.Shoulders]),
            new VolumeSet(day, Muscle.Triceps, []),
        };

        var week = WeeklyVolume.Calculate(sets)[IsoWeek.Of(day)];

        week[Muscle.Chest].Should().Be(2m);
        week[Muscle.Triceps].Should().Be(2m);
        week[Muscle.Shoulders].Should().Be(1m);
    }

    [Fact]
    public void Splits_by_iso_week_with_monday_starts()
    {
        var sunday = new DateOnly(2026, 10, 4);
        var monday = new DateOnly(2026, 10, 5);
        var result = WeeklyVolume.Calculate([new VolumeSet(sunday, Muscle.Back, []), new VolumeSet(monday, Muscle.Back, [])]);

        result.Should().HaveCount(2);
        result[IsoWeek.Of(sunday)][Muscle.Back].Should().Be(1m);
        IsoWeek.Of(monday).Should().Be(new IsoWeek(2026, 41));
        IsoWeek.Of(monday).Previous().Should().Be(IsoWeek.Of(sunday));
    }

    [Fact]
    public void Iso_week_across_new_year_belongs_to_the_right_year()
    {
        // 2027-01-01 is a Friday, in ISO week 53 of 2026.
        IsoWeek.Of(new DateOnly(2027, 1, 1)).Should().Be(new IsoWeek(2026, 53));
    }

    [Fact]
    public void Ignores_warmups_and_duplicate_or_primary_secondaries()
    {
        var day = new DateOnly(2026, 9, 30);
        var result = WeeklyVolume.Calculate(
        [
            new VolumeSet(day, Muscle.Quads, [Muscle.Glutes, Muscle.Glutes, Muscle.Quads]),
            new VolumeSet(day, Muscle.Quads, [Muscle.Glutes], IsWarmup: true),
        ])[IsoWeek.Of(day)];

        result[Muscle.Quads].Should().Be(1m);
        result[Muscle.Glutes].Should().Be(0.5m);
    }
}
