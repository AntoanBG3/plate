using FluentAssertions;
using Plate.Core.Training;

namespace Plate.Core.Tests;

public class ProgressionTests
{
    private static readonly ProgressionRules Rules = new(RepMin: 8, RepMax: 12, WorkingSets: 3, IncrementKg: 2.5m, IsBodyweight: false);

    private static IReadOnlyList<LoggedSet> Sets(params (decimal Kg, int Reps)[] sets) =>
        sets.Select(s => new LoggedSet(s.Kg, s.Reps)).ToList();

    private static ProgressionSuggestion? Suggest(ProgressionRules rules, params IReadOnlyList<LoggedSet>[] sessions) =>
        Progression.Suggest(rules, sessions);

    [Fact]
    public void A_failed_light_set_keeps_its_weight_when_there_is_no_positive_deload()
    {
        var result = Suggest(Rules, Sets((2.5m, 7)), Sets((2.5m, 6)))!;

        result.Kind.Should().Be(ProgressionKind.Hold);
        result.Sets.Should().OnlyContain(set => set.WeightKg == 2.5m);
    }

    [Fact]
    public void No_history_gives_no_suggestion()
    {
        Suggest(Rules).Should().BeNull();
        Suggest(Rules, Sets()).Should().BeNull("a session with no working sets is no history");
    }

    [Fact]
    public void All_sets_at_rep_max_adds_the_increment_and_resets_to_rep_min()
    {
        var s = Suggest(Rules, Sets((80, 12), (80, 12), (80, 12)))!;

        s.Kind.Should().Be(ProgressionKind.Progress);
        s.Sets.Should().HaveCount(3).And.OnlyContain(t => t.WeightKg == 82.5m && t.Reps == 8);
        s.Reason.ToString().Should().Be("All sets hit 12, +2.5 kg");
    }

    [Fact]
    public void Otherwise_holds_the_weight_and_adds_a_rep_per_set_capped_at_rep_max()
    {
        var s = Suggest(Rules, Sets((80, 12), (80, 10), (80, 9)))!;

        s.Kind.Should().Be(ProgressionKind.Hold);
        s.Sets.Select(t => (t.WeightKg, t.Reps)).Should().Equal((80m, 12), (80m, 11), (80m, 10));
        s.Reason.ToString().Should().Be("Hold 80 kg, add a rep");
    }

    [Fact]
    public void Below_rep_min_at_the_same_weight_twice_deloads_ten_percent_rounded_down()
    {
        var s = Suggest(Rules, Sets((80, 8), (80, 7), (80, 6)), Sets((80, 9), (80, 7), (80, 7)))!;

        s.Kind.Should().Be(ProgressionKind.Deload);
        // 80 * 0.9 = 72 → down to 70 on a 2.5 kg increment
        s.Sets.Should().OnlyContain(t => t.WeightKg == 70m && t.Reps == 8);
        s.Reason.ToString().Should().Be("Under 8 reps twice at 80 kg, deload to 70 kg");
    }

    [Fact]
    public void One_prior_session_cannot_deload()
    {
        var s = Suggest(Rules, Sets((80, 6), (80, 5), (80, 5)))!;

        s.Kind.Should().Be(ProgressionKind.Hold);
        s.Sets.Select(t => t.Reps).Should().Equal(7, 6, 6);
    }

    [Fact]
    public void Missing_reps_at_different_weights_does_not_deload()
    {
        var s = Suggest(Rules, Sets((82.5m, 6), (82.5m, 6), (82.5m, 6)), Sets((80, 7), (80, 7), (80, 7)))!;

        s.Kind.Should().Be(ProgressionKind.Hold);
        s.Sets.Should().OnlyContain(t => t.WeightKg == 82.5m);
    }

    [Fact]
    public void Mixed_weights_use_only_the_heaviest_sets()
    {
        // The lighter back-off set at 12 reps must not count toward progression.
        var s = Suggest(Rules, Sets((80, 12), (80, 12), (80, 12), (70, 12), (60, 15)))!;
        s.Kind.Should().Be(ProgressionKind.Progress);
        s.Sets[0].WeightKg.Should().Be(82.5m);

        var hold = Suggest(Rules, Sets((70, 12), (85, 9), (85, 8), (70, 12)))!;
        hold.Kind.Should().Be(ProgressionKind.Hold);
        hold.Sets.Select(t => (t.WeightKg, t.Reps)).Should().Equal((85m, 10), (85m, 9), (85m, 9));
    }

    [Fact]
    public void Rising_weights_keep_each_lighter_set_and_add_a_rep_at_the_top_weight()
    {
        var rules = Rules with { WorkingSets = 4 };
        var s = Suggest(rules, Sets((40, 17), (50, 13), (60, 11), (70, 10)))!;

        s.Kind.Should().Be(ProgressionKind.Hold);
        s.Sets.Select(t => (t.WeightKg, t.Reps)).Should().Equal((40m, 17), (50m, 13), (60m, 11), (70m, 11));
        s.Reason.ToString().Should().Be("Top weight: hold 70 kg, add a rep");
    }

    [Fact]
    public void Rising_weights_progress_when_the_top_weight_reaches_rep_max()
    {
        var rules = Rules with { WorkingSets = 4 };
        var s = Suggest(rules, Sets((40, 17), (50, 13), (60, 11), (70, 12)))!;

        s.Kind.Should().Be(ProgressionKind.Progress);
        s.Sets.Select(t => (t.WeightKg, t.Reps)).Should().Equal((40m, 17), (50m, 13), (60m, 11), (72.5m, 8));
        s.Reason.ToString().Should().Be("Hit 12 at the top weight, +2.5 kg");
    }

    [Fact]
    public void Rising_weights_with_several_top_sets_need_rep_max_on_all_of_them()
    {
        var hold = Suggest(Rules, Sets((70, 12), (80, 12), (80, 10)))!;
        hold.Kind.Should().Be(ProgressionKind.Hold);
        hold.Sets.Select(t => (t.WeightKg, t.Reps)).Should().Equal((70m, 12), (80m, 12), (80m, 11));

        var progress = Suggest(Rules, Sets((70, 12), (80, 12), (80, 12)))!;
        progress.Kind.Should().Be(ProgressionKind.Progress);
        progress.Sets.Select(t => (t.WeightKg, t.Reps)).Should().Equal((70m, 12), (82.5m, 8), (82.5m, 8));
    }

    [Fact]
    public void Rising_weights_cut_short_do_not_progress_and_repeat_the_top_weight()
    {
        var rules = Rules with { WorkingSets = 4 };
        var s = Suggest(rules, Sets((40, 15), (50, 13), (60, 12)))!;

        s.Kind.Should().Be(ProgressionKind.Hold);
        s.Sets.Select(t => (t.WeightKg, t.Reps)).Should().Equal((40m, 15), (50m, 13), (60m, 12), (60m, 12));
        s.Reason.ToString().Should().Be("Only 3 of 4 sets last time. Hold 60 kg");
    }

    [Fact]
    public void Rising_weights_past_the_planned_sets_keep_the_top_weight()
    {
        var s = Suggest(Rules, Sets((40, 15), (50, 13), (60, 11), (70, 9)))!;

        s.Sets.Select(t => (t.WeightKg, t.Reps)).Should().Equal((50m, 13), (60m, 11), (70m, 10));
    }

    [Fact]
    public void Rising_weights_deload_the_top_weight_and_never_put_a_lighter_set_above_it()
    {
        var s = Suggest(Rules, Sets((50, 12), (75, 8), (80, 6)), Sets((50, 12), (75, 8), (80, 7)))!;

        s.Kind.Should().Be(ProgressionKind.Deload);
        s.Sets.Select(t => (t.WeightKg, t.Reps)).Should().Equal((50m, 12), (70m, 8), (70m, 8));
        s.Reason.ToString().Should().Be("Under 8 reps twice at 80 kg, deload to 70 kg");
    }

    [Fact]
    public void A_weight_that_dropped_partway_still_holds_the_heaviest_for_every_set()
    {
        var s = Suggest(Rules, Sets((80, 9), (80, 8), (70, 10)))!;

        s.Sets.Select(t => (t.WeightKg, t.Reps)).Should().Equal((80m, 10), (80m, 9), (80m, 9));
        s.Reason.ToString().Should().Be("Only 2 of 3 sets last time. Hold 80 kg");
    }

    [Fact]
    public void Warmups_do_not_make_the_weights_rise()
    {
        IReadOnlyList<LoggedSet> sets = [new(40, 10, IsWarmup: true), new(80, 10), new(80, 9), new(80, 9)];
        var s = Suggest(Rules, sets)!;

        s.Sets.Should().OnlyContain(t => t.WeightKg == 80m);
        s.Reason.ToString().Should().Be("Hold 80 kg, add a rep");
    }

    [Theory]
    [InlineData(1.25, 20, 21.25, 17.5)] // 20 * 0.9 = 18 → down to 17.5, the multiple of 1.25 below
    [InlineData(5, 100, 105, 90)]
    [InlineData(5, 85, 90, 75)]         // 85 * 0.9 = 76.5 → down to 75
    public void Respects_the_increment(decimal increment, decimal weight, decimal progressed, decimal deloaded)
    {
        var rules = Rules with { IncrementKg = increment };

        Suggest(rules, Sets((weight, 12), (weight, 12), (weight, 12)))!.Sets[0].WeightKg.Should().Be(progressed);
        Suggest(rules, Sets((weight, 6), (weight, 6), (weight, 6)), Sets((weight, 7), (weight, 6), (weight, 6)))!
            .Sets[0].WeightKg.Should().Be(deloaded);
    }

    private static IReadOnlyList<LoggedSet> Rated(params (decimal Kg, int Reps, decimal? Rpe)[] sets) =>
        sets.Select(s => new LoggedSet(s.Kg, s.Reps, Rpe: s.Rpe)).ToList();

    [Fact]
    public void Reps_to_spare_on_every_set_add_two_increments()
    {
        var s = Suggest(Rules, Rated((80, 12, 7), (80, 12, 6.5m), (80, 13, 7)))!;

        s.Kind.Should().Be(ProgressionKind.Progress);
        s.Sets.Should().OnlyContain(t => t.WeightKg == 85 && t.Reps == 8);
        s.Reason.ToString().Should().Be("All sets hit 12 with reps to spare, +5 kg");
    }

    [Fact]
    public void One_harder_or_unrated_set_adds_one_increment()
    {
        foreach (var rpe in new decimal?[] { 7.5m, null })
        {
            var s = Suggest(Rules, Rated((80, 12, 7), (80, 12, 7), (80, 12, rpe)))!;
            s.Sets.Should().OnlyContain(t => t.WeightKg == 82.5m);
            s.Reason.ToString().Should().Be("All sets hit 12, +2.5 kg");
        }
    }

    [Theory]
    [InlineData(50, 55)]   // 5 kg is the tenth it may be
    [InlineData(47.5, 50)] // and here more than that
    public void Two_increments_are_at_most_a_tenth_of_the_load(decimal weight, decimal next) =>
        Suggest(Rules, Rated((weight, 12, 6), (weight, 12, 6), (weight, 12, 6)))!.Sets.Should().OnlyContain(t => t.WeightKg == next);

    [Fact]
    public void Rising_weights_add_two_increments_when_the_lighter_sets_were_easy_too()
    {
        var easy = Suggest(Rules, Rated((60, 12, 5), (70, 12, 6), (80, 12, 7)))!;
        easy.Sets.Should().Equal(new SetTarget(60, 12), new SetTarget(70, 12), new SetTarget(85, 8));
        easy.Reason.ToString().Should().Be("Hit 12 at the top weight with reps to spare, +5 kg");

        Suggest(Rules, Rated((60, 12, 8), (70, 12, 7), (80, 12, 7)))!.Sets[^1].WeightKg.Should().Be(82.5m);
    }

    [Fact]
    public void A_rating_alone_neither_deloads_nor_progresses()
    {
        var hard = Rated((80, 9, 10), (80, 9, 10), (80, 9, 10));
        Suggest(Rules, hard, hard)!.Should().BeEquivalentTo(Suggest(Rules, Sets((80, 9), (80, 9), (80, 9))));
        Suggest(Rules, Rated((80, 9, 5), (80, 9, 5), (80, 9, 5)))!.Kind.Should().Be(ProgressionKind.Hold);
    }

    [Fact]
    public void Hold_rounds_an_odd_weight_to_the_nearest_increment()
    {
        var s = Suggest(Rules, Sets((81, 9), (81, 9), (81, 9)))!;
        s.Sets[0].WeightKg.Should().Be(80m);
    }

    [Fact]
    public void Partial_session_does_not_progress_even_if_logged_sets_hit_rep_max()
    {
        var s = Suggest(Rules, Sets((80, 12), (80, 12)))!;

        s.Kind.Should().Be(ProgressionKind.Hold);
        s.Sets.Select(t => (t.WeightKg, t.Reps)).Should().Equal((80m, 12), (80m, 12), (80m, 12));
        s.Reason.ToString().Should().Be("Only 2 of 3 sets last time. Hold 80 kg");
    }

    [Fact]
    public void Warmups_are_ignored()
    {
        var sets = new List<LoggedSet>
        {
            new(40, 5, IsWarmup: true),
            new(60, 3, IsWarmup: true),
            new(80, 12), new(80, 12), new(80, 12),
        };

        Suggest(Rules, sets)!.Kind.Should().Be(ProgressionKind.Progress);

        var onlyWarmups = new List<LoggedSet> { new(40, 10, IsWarmup: true) };
        Suggest(Rules, onlyWarmups).Should().BeNull();
    }

    [Fact]
    public void A_session_with_only_warmups_is_skipped_when_looking_for_the_last_two()
    {
        var warmupOnly = new List<LoggedSet> { new(40, 10, IsWarmup: true) };
        var s = Suggest(Rules, Sets((80, 7), (80, 7), (80, 7)), warmupOnly, Sets((80, 6), (80, 6), (80, 6)))!;

        s.Kind.Should().Be(ProgressionKind.Deload);
    }

    [Fact]
    public void Bodyweight_without_added_weight_progresses_reps_only()
    {
        var rules = Rules with { IsBodyweight = true };
        var s = Suggest(rules, Sets((0, 12), (0, 12), (0, 10)))!;

        s.Sets.Select(t => (t.WeightKg, t.Reps)).Should().Equal((0m, 13), (0m, 13), (0m, 11));
        s.Reason.ToString().Should().Be("Bodyweight: one more rep per set");
    }

    [Fact]
    public void Bodyweight_never_deloads_without_added_weight()
    {
        var rules = Rules with { IsBodyweight = true };
        var s = Suggest(rules, Sets((0, 5), (0, 5), (0, 4)), Sets((0, 5), (0, 4), (0, 4)))!;

        s.Kind.Should().Be(ProgressionKind.Hold);
        s.Sets.Should().OnlyContain(t => t.WeightKg == 0);
    }

    [Fact]
    public void Bodyweight_with_added_weight_follows_the_normal_rules()
    {
        var rules = Rules with { IsBodyweight = true };
        var s = Suggest(rules, Sets((10, 12), (10, 12), (10, 12)))!;

        s.Kind.Should().Be(ProgressionKind.Progress);
        s.Sets[0].WeightKg.Should().Be(12.5m);
    }

    [Fact]
    public void More_planned_sets_than_last_time_repeat_the_last_sets_target()
    {
        var rules = Rules with { WorkingSets = 4 };
        var s = Suggest(rules, Sets((80, 10), (80, 9), (80, 9)))!;

        s.Sets.Select(t => t.Reps).Should().Equal(11, 10, 10, 10);
    }

    private static readonly ProgressionRules Hold = Rules with { IsBodyweight = true, IsTimed = true };

    private static IReadOnlyList<LoggedSet> Holds(params (decimal Kg, int Seconds)[] sets) =>
        sets.Select(s => new LoggedSet(s.Kg, 0, Seconds: s.Seconds)).ToList();

    [Fact]
    public void A_timed_set_is_held_a_little_longer_at_its_own_weight()
    {
        var result = Suggest(Hold, Holds((0, 60), (0, 45)))!;

        result.Kind.Should().Be(ProgressionKind.Hold);
        result.Sets.Should().Equal(new SetTarget(0, 65), new SetTarget(0, 50), new SetTarget(0, 50));
        result.Reason.ToString().Should().Be("Hold each set 5 s longer");
        Suggest(Hold, Holds((10, 40)))!.Sets.Should().OnlyContain(s => s == new SetTarget(10, 45));
    }

    [Fact]
    public void Holds_stop_growing_at_two_minutes_and_a_longer_one_is_not_cut()
    {
        var result = Suggest(Hold, Holds((0, 118), (0, 120), (0, 150)))!;
        result.Sets.Select(s => s.Reps).Should().Equal(120, 120, 150);
        result.Reason.ToString().Should().Be("Hold each set 5 s longer");

        Suggest(Hold, Holds((0, 120), (0, 150)))!.Reason.ToString().Should().Be("Only 2 of 3 sets last time. Hold 120 s on each");
        Suggest(Hold, Holds((0, 120), (0, 150), (0, 120)))!.Reason.ToString().Should().StartWith("All sets held 120 s");
    }

    [Fact]
    public void Repetitions_say_nothing_about_a_hold_nor_the_other_way_round()
    {
        Suggest(Hold, Sets((0, 45))).Should().BeNull();
        Suggest(Rules, Holds((20, 45))).Should().BeNull();
        Suggest(Hold, [new LoggedSet(0, 0, IsWarmup: true, Seconds: 20)]).Should().BeNull();
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(3600, true)]
    [InlineData(0, false)]
    [InlineData(3601, false)]
    public void A_timed_set_is_one_second_to_an_hour(int seconds, bool valid) =>
        (SetRules.Validate(0, seconds, null, timed: true) is null).Should().Be(valid);

    [Fact]
    public void Repetitions_keep_their_own_limit() => SetRules.Validate(0, 201, null).Should().NotBeNull();
}
