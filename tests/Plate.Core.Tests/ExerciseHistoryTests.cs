using FluentAssertions;
using Plate.Core.Domain;
using Plate.Core.Training;

namespace Plate.Core.Tests;

public class ExerciseHistoryTests
{
    private static readonly DateOnly Day = new(2026, 12, 1);
    private static readonly DateOnly Today = new(2027, 1, 2);

    private static DoneSets On(int day, params LoggedSet[] sets) => new(Day.AddDays(day), sets);

    private static LoggedSet Set(decimal kg, int reps) => new(kg, reps);

    private static LoggedSet Hold(int seconds, decimal kg = 0) => new(kg, 0, Seconds: seconds);

    [Fact]
    public void The_best_estimate_and_the_heaviest_weight_keep_their_own_days()
    {
        var h = ExerciseHistory.Of([On(3, Set(90, 5)), On(2, Set(100, 1)), On(1, Set(80, 12))], timed: false, assisted: false, Today);

        h.Best.Should().Be(new DatedValue(Day.AddDays(1), 112));
        h.Heaviest.Should().Be(new DatedValue(Day.AddDays(2), 100));
        h.Series.Select(p => p.Value).Should().Equal(112, 100, 105);
    }

    [Fact]
    public void Dumbbells_counted_another_way_since_compare_in_one_way_and_are_listed_as_typed()
    {
        static LoggedSet Dumbbells(decimal kg, DumbbellLoad load) => new(kg, 1, Load: new(DumbbellLoad: load));
        DoneSets[] sessions = [On(2, Dumbbells(40, DumbbellLoad.Total)), On(1, Dumbbells(22, DumbbellLoad.PerHand))];

        var h = ExerciseHistory.Of(sessions, false, false, Today);

        h.Heaviest.Should().Be(new DatedValue(Day.AddDays(1), 44), "the last workout counted them together");
        h.Sessions.Should().Equal(sessions);
        ExerciseHistory.Of(sessions, false, false, Today, DumbbellLoad.PerHand).Series.Select(p => p.Value).Should().Equal(22, 20);
    }

    [Fact]
    public void A_best_reached_twice_is_dated_to_the_first_time() =>
        ExerciseHistory.Of([On(2, Set(80, 8)), On(1, Set(80, 8))], false, false, Today).Best!.Date.Should().Be(Day.AddDays(1));

    [Fact]
    public void Ten_sessions_are_drawn_and_eight_are_listed_newest_first()
    {
        var sessions = Enumerable.Range(1, 12).Reverse().Select(i => On(i, Set(50 + i, 1))).ToList();

        var h = ExerciseHistory.Of(sessions, false, false, Today);

        h.Series.Select(p => p.Value).Should().Equal(Enumerable.Range(53, 10).Select(v => (decimal)v));
        h.Sessions.Select(s => s.Date).Should().Equal(Enumerable.Range(5, 8).Reverse().Select(i => Day.AddDays(i)));
    }

    [Fact]
    public void A_timed_exercise_compares_holds_and_lists_sets_from_when_it_counted_reps()
    {
        var h = ExerciseHistory.Of([On(3, Hold(45), Hold(60, 10)), On(2, Hold(50)), On(1, Set(20, 10))], timed: true, assisted: false, Today);

        h.Best.Should().Be(new DatedValue(Day.AddDays(3), 60));
        h.Heaviest.Should().Be(new DatedValue(Day.AddDays(3), 10));
        h.Series.Select(p => p.Value).Should().Equal(50, 60);
        h.Sessions.Should().HaveCount(3);
    }

    [Fact]
    public void An_assisted_exercise_gives_the_least_help_and_none_counts()
    {
        var rules = new LoadRules(1, 80, IsAssisted: true);
        var h = ExerciseHistory.Of([On(2, new LoggedSet(0, 3, Load: rules)), On(1, new LoggedSet(20, 8, Load: rules))], false, assisted: true, Today);

        h.Heaviest.Should().Be(new DatedValue(Day.AddDays(2), 0));
        h.Best!.Value.Should().Be(88, "80 kg lifted without help for 3 reps");
    }

    [Fact]
    public void Bodyweight_without_added_weight_has_no_heaviest_and_a_set_of_zero_reps_counts_for_nothing()
    {
        ExerciseHistory.Of([On(1, Set(0, 12))], false, false, Today).Heaviest.Should().BeNull();
        var failed = ExerciseHistory.Of([On(1, Set(120, 0))], false, false, Today);
        (failed.Best, failed.Heaviest).Should().Be((null, null));
        failed.Sessions.Should().ContainSingle("it is still what was done that day");
    }

    [Fact]
    public void The_recent_best_forgets_what_is_over_ninety_days_old()
    {
        IReadOnlyList<DoneSets> sessions = [new(Today.AddDays(-89), [Set(80, 1)]), new(Today.AddDays(-90), [Set(100, 1)])];

        var h = ExerciseHistory.Of(sessions, false, false, Today);

        h.Best!.Value.Should().Be(100);
        h.RecentBest!.Value.Should().Be(80);
        ExerciseHistory.Of(sessions, false, false, Today.AddDays(1)).RecentBest.Should().BeNull();
    }

    [Fact]
    public void Nothing_done_gives_nothing() =>
        ExerciseHistory.Of([], false, false, Today).Should().BeEquivalentTo(new ExerciseHistory(null, null, [], []));
}
