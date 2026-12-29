using FluentAssertions;
using Plate.Core.Domain;
using Plate.Core.Nutrition;

namespace Plate.Core.Tests;

public class CutCheckTests
{
    private static readonly DateOnly Today = new(2026, 10, 5);

    private static UserProfile Cut(decimal rate = 0.5m, int startedDaysAgo = 30) => new()
    {
        Goal = Goal.Cut, TargetRatePercentPerWeek = rate, HeightCm = 180, BirthYear = 1996, CutStartedOn = Today.AddDays(-startedDaysAgo),
    };

    // A steady trend: one weigh-in a day, losing lossKgPerDay, for 60 days up to today.
    private static List<WeighIn> Losing(decimal lossKgPerWeek) =>
        Enumerable.Range(0, 60).Select(i => new WeighIn(Today.AddDays(i - 59), 90m - lossKgPerWeek / 7 * i)).ToList();

    private static WeekSummary Week(decimal protein, int days = 7) => new(days, 2000, protein, 60, 200, 3, 7, null, 0, null, 0);

    private static IReadOnlyList<CutCheckIn> Checks(UserProfile p, List<WeighIn> weighIns, WeekSummary? week = null) =>
        CutCheck.For(p, Today, weighIns, week, MacroTargets.Calculate(2000, p, TrendWeight.On(weighIns, Today), Today));

    [Fact]
    public void A_break_overlaps_its_own_week_before_and_after_sync()
    {
        var profile = Cut();
        CutCheck.StartBreak(profile, Today);

        CutCheck.BreakOverlaps(profile, Today.AddDays(-7), Today.AddDays(-1)).Should().BeFalse();
        CutCheck.Sync(profile, Today.AddDays(14)).Should().BeTrue();
        CutCheck.BreakOverlaps(profile, Today.AddDays(7), Today.AddDays(13)).Should().BeTrue();
    }

    [Fact]
    public void Losing_over_1_percent_a_week_and_over_one_and_a_half_times_the_rate_is_too_fast()
    {
        var check = Checks(Cut(), Losing(1.2m)).Single(c => c.Kind == CutCheckKind.TooFast);

        check.LossPercentPerWeek.Should().BeApproximately(1.4m, 0.1m);
    }

    [Theory]
    [InlineData(0.8, 0.5)]   // under 1% a week
    [InlineData(1.2, 1.0)]   // over 1%, but under 1.5 times a 1% target
    public void Otherwise_the_pace_is_fine(double lossKg, double rate) =>
        Checks(Cut((decimal)rate), Losing((decimal)lossKg)).Should().NotContain(c => c.Kind == CutCheckKind.TooFast);

    [Fact]
    public void The_pace_is_not_taken_from_before_a_long_gap()
    {
        List<WeighIn> weighIns = [new(Today.AddDays(-60), 95m), .. Enumerable.Range(0, 5).Select(d => new WeighIn(Today.AddDays(d - 4), 80m))];
        Checks(Cut(), weighIns).Should().NotContain(c => c.Kind == CutCheckKind.TooFast);
    }

    [Fact]
    public void The_pace_needs_14_days_of_trend()
    {
        var recent = Losing(1.5m).TakeLast(10).ToList();
        Checks(Cut(), recent).Should().NotContain(c => c.Kind == CutCheckKind.TooFast);
    }

    [Theory]
    [InlineData(129, true)]
    [InlineData(130, false)]
    public void A_weekly_protein_average_under_the_minimum_is_flagged(int protein, bool flagged)
    {
        // 1.6 * 80-ish kg trend gives a 130 g minimum here.
        var weighIns = Losing(0.4m).Select(w => w with { WeightKg = 81m }).ToList();
        Checks(Cut(), weighIns, Week(protein)).Any(c => c.Kind == CutCheckKind.ProteinLow).Should().Be(flagged);
        Checks(Cut(), weighIns, Week(protein, days: 4)).Should().NotContain(c => c.Kind == CutCheckKind.ProteinLow, "the average of 4 days is called unreliable on the same page");
    }

    [Theory]
    [InlineData(83, false)]
    [InlineData(84, true)]
    public void A_break_is_offered_after_12_weeks(int days, bool offered) =>
        Checks(Cut(startedDaysAgo: days), Losing(0.4m)).Any(c => c.Kind == CutCheckKind.BreakOffer).Should().Be(offered);

    [Fact]
    public void The_break_offer_says_how_long_the_cut_has_really_been() =>
        Checks(Cut(startedDaysAgo: 146), Losing(0.4m)).Single(c => c.Kind == CutCheckKind.BreakOffer).Weeks.Should().Be(20);

    [Fact]
    public void Nothing_shows_when_not_cutting_during_a_break_or_while_dismissed()
    {
        var maintain = Cut(startedDaysAgo: 100);
        maintain.Goal = Goal.Maintain;
        Checks(maintain, Losing(1.5m)).Should().BeEmpty();

        var onBreak = Cut(startedDaysAgo: 100);
        onBreak.DietBreakUntil = Today;
        Checks(onBreak, Losing(1.5m)).Should().BeEmpty();

        var dismissed = Cut(startedDaysAgo: 100);
        dismissed.CutCheckDismissedUntil = Today;
        Checks(dismissed, Losing(1.5m)).Should().BeEmpty();
        dismissed.CutCheckDismissedUntil = Today.AddDays(-1);
        Checks(dismissed, Losing(1.5m)).Should().NotBeEmpty("a dismissal hides check-ins through its day only");
    }

    [Fact]
    public void During_a_break_the_target_is_maintenance_with_the_cut_protein_aim()
    {
        var p = Cut();
        p.DietBreakUntil = Today;
        var target = GoalTargets.Calculate(2500, p, 80m, Today);

        target.Kcal.Should().Be(2500);
        target.ProteinG.Should().Be(175, "2.2 g/kg, the cut aim, stays");
        GoalTargets.Calculate(2500, p, 80m, Today.AddDays(1)).Kcal.Should().Be(2060, "the cut resumes the day after");
    }

    [Fact]
    public void Starting_a_break_runs_it_for_14_days_including_today() =>
        CutCheck.BreakUntil(Today).Should().Be(Today.AddDays(13));

    [Fact]
    public void After_a_break_the_cut_restarts_the_day_after_it_ends()
    {
        var p = Cut(startedDaysAgo: 100);
        p.DietBreakUntil = Today.AddDays(-3);

        CutCheck.Sync(p, Today).Should().BeTrue();
        (p.CutStartedOn, p.DietBreakUntil).Should().Be((Today.AddDays(-2), (DateOnly?)null));
        CutCheck.Sync(p, Today).Should().BeFalse("nothing left to change");
    }

    [Fact]
    public void The_plan_counts_from_its_last_change_or_from_the_end_of_the_last_break()
    {
        var p = Cut(startedDaysAgo: 100);
        CutCheck.PlanSince(p, Today).Should().Be(Today.AddDays(-100));

        p.DietBreakUntil = Today;
        CutCheck.PlanSince(p, Today).Should().Be(Today.AddDays(-100), "still on the break");
        p.DietBreakUntil = Today.AddDays(-3);
        CutCheck.PlanSince(p, Today).Should().Be(Today.AddDays(-2), "before Today is opened and stores it");

        p.GoalChangedOn = Today.AddDays(-1);
        CutCheck.PlanSince(p, Today).Should().Be(Today.AddDays(-1));
        CutCheck.PlanSince(new UserProfile(), Today).Should().BeNull();
    }

    [Fact]
    public void Ending_a_break_early_restarts_the_cut_today()
    {
        var p = Cut(startedDaysAgo: 100);
        p.DietBreakUntil = Today.AddDays(5);

        CutCheck.EndBreak(p, Today);

        (p.CutStartedOn, p.DietBreakUntil).Should().Be((Today, (DateOnly?)null));
    }

    [Fact]
    public void Ending_a_break_that_has_run_out_restarts_the_cut_the_day_after_it()
    {
        var p = Cut(startedDaysAgo: 100);
        p.DietBreakUntil = Today.AddDays(-3);

        CutCheck.EndBreak(p, Today); // from a page left open past the break

        (p.CutStartedOn, p.DietBreakUntil).Should().Be((Today.AddDays(-2), (DateOnly?)null));
    }

    [Fact]
    public void A_cut_without_a_start_date_starts_counting_today()
    {
        var p = Cut();
        p.CutStartedOn = null;

        CutCheck.Sync(p, Today).Should().BeTrue();
        p.CutStartedOn.Should().Be(Today);
    }

    [Fact]
    public void Changing_the_goal_starts_or_clears_the_cut()
    {
        var p = new UserProfile { Goal = Goal.Cut };
        CutCheck.GoalChanged(p, Goal.Maintain, Today);
        p.CutStartedOn.Should().Be(Today);

        p.CutStartedOn = Today.AddDays(-50);
        CutCheck.GoalChanged(p, Goal.Cut, Today);
        p.CutStartedOn.Should().Be(Today.AddDays(-50), "staying on a cut keeps its start");

        p.Goal = Goal.Maintain;
        p.DietBreakUntil = Today.AddDays(3);
        CutCheck.GoalChanged(p, Goal.Cut, Today);
        (p.CutStartedOn, p.DietBreakUntil).Should().Be(((DateOnly?)null, (DateOnly?)null));
    }

    [Fact]
    public void The_day_the_goal_or_its_pace_changed_is_kept()
    {
        var p = new UserProfile();
        CutCheck.SetGoal(p, Goal.Maintain, 0.5m, Today, null);
        (p.TargetRatePercentPerWeek, p.GoalChangedOn).Should().Be((0m, (DateOnly?)null), "maintaining has no pace, so nothing changed");

        CutCheck.SetGoal(p, Goal.Cut, 0.5m, Today, null);
        (p.Goal, p.TargetRatePercentPerWeek, p.GoalChangedOn, p.CutStartedOn).Should().Be((Goal.Cut, 0.5m, Today, Today));

        CutCheck.SetGoal(p, Goal.Cut, 0.5m, Today.AddDays(5), null);
        p.GoalChangedOn.Should().Be(Today, "saving the page again changes nothing");

        CutCheck.SetGoal(p, Goal.Cut, 1, Today.AddDays(9), null);
        (p.GoalChangedOn, p.CutStartedOn).Should().Be((Today.AddDays(9), Today), "a new pace is a new plan in the same cut");
    }

    [Fact]
    public void Going_back_to_the_plan_the_same_day_is_no_change()
    {
        var p = Cut(startedDaysAgo: 40);
        p.GoalChangedOn = Today.AddDays(-20);

        CutCheck.SetGoal(p, Goal.Maintain, 0, Today, null);
        CutCheck.SetGoal(p, Goal.Bulk, 0.25m, Today, null);
        (p.GoalChangedOn, p.CutStartedOn).Should().Be((Today, (DateOnly?)null));
        CutCheck.SetGoal(p, Goal.Cut, 0.5m, Today, null);
        (p.GoalChangedOn, p.CutStartedOn).Should().Be((Today.AddDays(-20), Today.AddDays(-40)));

        CutCheck.SetGoal(p, Goal.Cut, 0.7m, Today, null);
        p.GoalChangedOn.Should().Be(Today, "another pace is a change");

        CutCheck.SetGoal(p, Goal.Cut, 0.5m, Today.AddDays(1), null);
        p.GoalChangedOn.Should().Be(Today.AddDays(1), "a day later it is a new plan");
    }

    [Fact]
    public void A_cut_left_during_its_diet_break_starts_again()
    {
        var p = Cut(startedDaysAgo: 100);
        CutCheck.StartBreak(p, Today);

        CutCheck.SetGoal(p, Goal.Maintain, 0, Today, null);
        CutCheck.SetGoal(p, Goal.Cut, 0.5m, Today, null);

        (p.GoalChangedOn, p.CutStartedOn, p.DietBreakUntil).Should().Be((Today, Today, (DateOnly?)null));
    }

    [Theory]
    [InlineData(Goal.Cut, Goal.Bulk, 80.0, false)]
    [InlineData(Goal.Bulk, Goal.Cut, 80.0, false)]
    [InlineData(Goal.Cut, Goal.Cut, 74.0, true)] // reached, which the analysis then says
    [InlineData(Goal.Cut, Goal.Maintain, 80.0, true)]
    [InlineData(Goal.Maintain, Goal.Cut, 76.0, true)]
    [InlineData(Goal.Maintain, Goal.Cut, 75.9, false)]
    [InlineData(Goal.Maintain, Goal.Bulk, 74.0, true)]
    [InlineData(Goal.Maintain, Goal.Bulk, 80.0, false)]
    [InlineData(Goal.Maintain, Goal.Bulk, null, true)]
    public void A_goal_weight_of_75_kg_stays_only_with_a_goal_it_fits(Goal previous, Goal goal, double? weight, bool kept)
    {
        var p = new UserProfile { Goal = previous, TargetRatePercentPerWeek = 0.5m, GoalWeightKg = 75 };

        CutCheck.SetGoal(p, goal, 0.5m, Today, (decimal?)weight);

        p.GoalWeightKg.Should().Be(kept ? 75 : null);
    }

    [Fact]
    public void Going_back_to_a_cut_whose_diet_break_is_over_keeps_its_start_after_the_break()
    {
        var p = Cut(startedDaysAgo: 100);
        p.DietBreakUntil = Today.AddDays(-5);

        CutCheck.SetGoal(p, Goal.Maintain, 0, Today, null);
        CutCheck.SetGoal(p, Goal.Cut, 0.5m, Today, null);

        (p.GoalChangedOn, p.CutStartedOn, p.DietBreakUntil).Should().Be(((DateOnly?)null, Today.AddDays(-4), (DateOnly?)null));
    }

    [Fact]
    public void The_first_plan_starts_with_the_setup_and_the_default_before_it_is_no_plan_to_go_back_to()
    {
        var p = new UserProfile();
        CutCheck.SetGoal(p, Goal.Maintain, 0, Today, null);
        CutCheck.FirstPlan(p, Today);
        CutCheck.PlanSince(p, Today).Should().Be(Today);

        p = new UserProfile();
        CutCheck.SetGoal(p, Goal.Cut, 0.5m, Today, null);
        CutCheck.FirstPlan(p, Today);
        CutCheck.SetGoal(p, Goal.Maintain, 0, Today, null);
        CutCheck.PlanSince(p, Today).Should().Be(Today);
    }
}
