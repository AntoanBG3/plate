using FluentAssertions;
using Plate.Core.Domain;
using Plate.Core.Nutrition;

namespace Plate.Core.Tests;

public class TrendWeightTests
{
    private static readonly DateOnly Day1 = new(2026, 1, 1);

    [Fact]
    public void Is_empty_without_weigh_ins() =>
        TrendWeight.Series([], Day1).Should().BeEmpty();

    [Fact]
    public void Is_seeded_with_the_first_weigh_in_and_moves_a_tenth_of_the_way_each_day()
    {
        var series = TrendWeight.Series([new(Day1, 80m), new(Day1.AddDays(1), 81m), new(Day1.AddDays(2), 79m)], Day1.AddDays(2));

        series.Select(p => p.TrendKg).Should().Equal(80m, 80.1m, 79.99m);
        series.Select(p => p.RawKg).Should().Equal(80m, 81m, 79m);
    }

    [Fact]
    public void Carries_the_trend_forward_on_days_without_a_weigh_in()
    {
        var series = TrendWeight.Series([new(Day1, 80m), new(Day1.AddDays(3), 84m)], Day1.AddDays(5));

        series.Should().HaveCount(6);
        series.Select(p => p.TrendKg).Should().Equal(80m, 80m, 80m, 80.4m, 80.4m, 80.4m);
        series[1].RawKg.Should().BeNull();
    }

    [Fact]
    public void Starts_at_the_first_weigh_in_and_ignores_later_ones()
    {
        var series = TrendWeight.Series([new(Day1.AddDays(2), 70m), new(Day1.AddDays(9), 90m)], Day1.AddDays(4));

        series.Select(p => p.Date).Should().Equal(Day1.AddDays(2), Day1.AddDays(3), Day1.AddDays(4));
        series.Should().OnlyContain(p => p.TrendKg == 70m);
    }

    [Fact]
    public void On_returns_null_before_the_first_weigh_in()
    {
        TrendWeight.On([new(Day1.AddDays(1), 70m)], Day1).Should().BeNull();
        TrendWeight.On([new(Day1, 70m)], Day1.AddDays(3)).Should().Be(70m);
    }

    [Theory]
    [InlineData(27, 93)]
    [InlineData(28, 75)]
    public void Starts_again_at_a_weigh_in_28_days_after_the_previous_one(int days, decimal expected)
    {
        var series = TrendWeight.Series([new(Day1, 95m), new(Day1.AddDays(days), 75m)], Day1.AddDays(days));

        series[^1].TrendKg.Should().Be(expected);
        series[^2].TrendKg.Should().Be(95m, "the trend is carried until then");
        series.Count(p => p.Starts).Should().Be(days == 28 ? 2 : 1);
    }

    [Fact]
    public void A_weight_from_years_ago_does_not_move_todays_trend()
    {
        var recent = Enumerable.Range(0, 10).Select(d => new WeighIn(Day1.AddDays(d), 75m)).ToList();

        TrendWeight.On([new(Day1.AddYears(-10), 95m), .. recent], Day1.AddDays(9)).Should().Be(75m);
    }

    [Fact]
    public void Two_days_are_compared_only_within_one_trend()
    {
        WeighIn[] weighIns = [new(Day1, 95m), new(Day1.AddDays(40), 75m), new(Day1.AddDays(41), 76m)];

        TrendWeight.Between(weighIns, Day1.AddDays(40), Day1.AddDays(41)).Should().Be((75m, 75.1m));
        TrendWeight.Between(weighIns, Day1.AddDays(39), Day1.AddDays(41)).Should().BeNull();
        TrendWeight.Between(weighIns, Day1.AddDays(5), Day1.AddDays(9)).Should().Be((95m, 95m));
        TrendWeight.Between(weighIns, Day1.AddDays(-1), Day1.AddDays(9)).Should().BeNull();

        var days = TrendWeight.Series(weighIns, Day1.AddDays(41));
        TrendWeight.Change(days).Should().BeNull();
        TrendWeight.Change(days[39..]).Should().BeNull();
        TrendWeight.Change(days[40..]).Should().Be(0.1m, "it may begin on the day the trend starts");
        TrendWeight.Change(days[41..]).Should().BeNull();
    }
}

public class AdaptiveMaintenanceTests
{
    private static readonly DateOnly Start = new(2026, 1, 1);
    private static readonly AdaptiveMissing Nothing = new(0, 0, 0);

    /// <summary>Builds daily weigh-ins and intake from day 0 up to (not including) <paramref name="days"/>.</summary>
    private sealed class History
    {
        public List<WeighIn> WeighIns { get; } = [];
        public Dictionary<DateOnly, decimal> Intake { get; } = [];

        public History Days(int from, int to, Func<int, decimal?> weight, Func<int, decimal?> kcal)
        {
            for (var d = from; d < to; d++)
            {
                var date = Start.AddDays(d);
                if (weight(d) is { } w)
                {
                    WeighIns.Add(new WeighIn(date, w));
                }

                if (kcal(d) is { } k)
                {
                    Intake[date] = k;
                }
            }

            return this;
        }

        public MaintenanceResult? On(int day, int? prior, int? lastAdaptive = null, int recent = 1) =>
            AdaptiveMaintenance.Calculate(new MaintenanceInput(Start.AddDays(day), prior, lastAdaptive, WeighIns, Intake, lastAdaptive is null ? 0 : recent));
    }

    [Fact]
    public void Stable_weight_at_a_known_intake_returns_that_intake()
    {
        var history = new History().Days(0, 28, _ => 80m, _ => 2400m);

        history.On(28, prior: 2400).Should().Be(new MaintenanceResult(2400, MaintenanceMethod.Adaptive, 28, 1m, false, Nothing));
    }

    [Fact]
    public void The_window_starts_with_the_trend_after_a_long_gap()
    {
        // 95 kg long ago, then 75 kg every day: the 20 kg between them are not weight lost in the window.
        var history = new History().Days(0, 1, _ => 95m, _ => null).Days(100, 116, _ => 75m, _ => 2400m);

        var result = history.On(116, prior: 2400)!;

        result.TdeeKcal.Should().Be(2400);
        result.Method.Should().Be(MaintenanceMethod.Adaptive);
        result.DaysOfData.Should().Be(16);
    }

    [Fact]
    public void The_first_estimate_goes_most_of_the_way_from_a_wrong_prior()
    {
        // 28 daily weigh-ins: the line is off by 0.6 / sqrt(28 * (28² - 1) / 12) kg a day, 108 kcal, and with 100 kcal for
        // the food 147 kcal. 400² / (400² + 147²) = 0.88 of the 200 kcal.
        var history = new History().Days(0, 28, _ => 80m, _ => 2400m);

        history.On(28, prior: 2600)!.TdeeKcal.Should().Be(2424);
    }

    [Fact]
    public void One_update_never_moves_it_more_than_250_kcal()
    {
        var history = new History().Days(0, 28, _ => 80m, _ => 2400m);

        history.On(28, prior: 3400)!.TdeeKcal.Should().Be(3150);
        history.On(28, prior: 1400)!.TdeeKcal.Should().Be(1650);
    }

    [Fact]
    public void Fewer_weigh_ins_move_it_less()
    {
        var daily = new History().Days(0, 28, _ => 80m, _ => 2400m).On(28, prior: 2600)!;
        var twiceAWeek = new History().Days(0, 28, d => d % 7 is 0 or 3 ? 80m : null, _ => 2400m).On(28, prior: 2600)!;

        twiceAWeek.Method.Should().Be(MaintenanceMethod.Adaptive);
        twiceAWeek.TdeeKcal.Should().BeInRange(daily.TdeeKcal + 1, 2599);
    }

    [Fact]
    public void An_estimate_confirmed_by_earlier_ones_moves_less()
    {
        var history = new History().Days(0, 28, _ => 80m, _ => 2400m);

        var moves = new[] { 1, 2, 3, 8 }.Select(recent => 2600 - history.On(28, prior: null, lastAdaptive: 2600, recent)!.TdeeKcal).ToList();

        moves.Should().BeInDescendingOrder();
        moves[2].Should().Be(moves[3], "it never counts as surer than 100 kcal, so a real change still gets through");
        moves[3].Should().BeGreaterThan(50);
    }

    [Fact]
    public void Steady_loss_of_half_a_kilo_a_week_at_2000_kcal_converges_near_2550_also_with_three_weigh_ins_a_week()
    {
        foreach (var daily in new[] { true, false })
        {
            var history = new History().Days(0, 28 + 7 * 12, d => daily || d % 7 is 0 or 2 or 4 ? 90m - 0.5m * d / 7m : null, _ => 2000m);

            var estimates = WeeklyUpdates(history, prior: 2000, weeks: 12);

            estimates.Should().BeInAscendingOrder();
            estimates[3].Should().BeGreaterThan(2385, "five weeks after the first weigh-in it is over 70% of the way");
            estimates[^1].Should().BeInRange(2530, 2552);
        }
    }

    [Fact]
    public void Noisy_weights_hardly_move_a_right_estimate()
    {
        var random = new Random(42);
        var history = new History().Days(0, 14 + 7 * 10, _ => 80m + (decimal)(random.NextDouble() * 12 - 6), _ => 2500m);

        // ±6 kg from day to day: the line through it says little, so little of it counts.
        WeeklyUpdates(history, prior: 2500, weeks: 10).Should().OnlyContain(kcal => kcal >= 2400 && kcal <= 2600);
    }

    [Fact]
    public void Food_on_fewer_than_two_days_of_three_carries_the_last_adaptive_estimate_forward()
    {
        // 18 of 28 days; 19 are needed.
        var history = new History().Days(0, 28, _ => 80m, d => d < 18 ? 2400m : null);

        var withAdaptive = history.On(28, prior: 2200, lastAdaptive: 2600)!;
        withAdaptive.Method.Should().Be(MaintenanceMethod.Initial);
        withAdaptive.TdeeKcal.Should().Be(2600);
        withAdaptive.LoggingCompleteness.Should().BeApproximately(18m / 28m, 0.0001m);
        withAdaptive.Missing.Should().Be(new AdaptiveMissing(0, 1, 0));

        history.On(28, prior: 2200)!.TdeeKcal.Should().Be(2200, "with no adaptive estimate yet, the prior is carried");
        new History().Days(0, 28, _ => 80m, d => d < 19 ? 2400m : null).On(28, prior: 2400)!.Method.Should().Be(MaintenanceMethod.Adaptive);
    }

    [Theory]
    [InlineData(21, 14)]
    [InlineData(22, 15)]
    public void Two_days_of_three_is_rounded_up(int days, int needed)
    {
        new History().Days(0, days, _ => 80m, d => d < needed ? 2400m : null).On(days, prior: 2400)!.Missing.Should().Be(Nothing);
        new History().Days(0, days, _ => 80m, d => d < needed - 1 ? 2400m : null).On(days, prior: 2400)!.Missing.FoodDays.Should().Be(1);
    }

    [Fact]
    public void Days_under_200_kcal_count_as_unlogged_and_are_left_out_of_the_average()
    {
        new History().Days(0, 28, _ => 80m, d => d < 18 ? 2400m : 150m).On(28, prior: 2400)!.Missing.FoodDays.Should().Be(1);
        new History().Days(0, 28, _ => 80m, d => d is 3 or 10 or 16 ? 100m : 2400m).On(28, prior: 2400)!.TdeeKcal.Should().Be(2400);
    }

    [Fact]
    public void Five_weigh_ins_over_ten_days_are_enough()
    {
        // Three weeks of food, weighed on some days.
        AdaptiveMissing Missing(params int[] weighed) =>
            new History().Days(0, 21, d => weighed.Contains(d) ? 80m : null, _ => 2400m).On(21, prior: 2400)!.Missing;

        Missing(0, 5, 10, 15, 20).Should().Be(Nothing);
        Missing(0, 5, 10, 20).Should().Be(new AdaptiveMissing(1, 0, 0));
        Missing(0, 20).Should().Be(new AdaptiveMissing(3, 0, 0));
        Missing(4, 5, 6, 7, 13).Should().Be(new AdaptiveMissing(1, 0, 0), "the first and the last are 9 days apart, and it was a week ago");
        Missing(4, 5, 6, 7, 14).Should().Be(Nothing);
    }

    [Fact]
    public void A_weigh_in_too_close_to_the_others_says_when_the_next_one_counts()
    {
        // The first one is out of the window by now: the others are from its last five days.
        MaintenanceResult On(int day) => new History().Days(0, day, d => d is 0 or (>= 26 and <= 30) ? 80m : null, _ => 2400m).On(day, prior: 2400)!;

        On(31).Missing.Should().Be(new AdaptiveMissing(1, 0, 0, NextWeighInDays: 5));
        On(35).Missing.Should().Be(new AdaptiveMissing(1, 0, 0, NextWeighInDays: 1));
        On(36).Missing.Should().Be(new AdaptiveMissing(1, 0, 0), "one today is 10 days after the first");
    }

    [Fact]
    public void It_says_what_is_missing_from_the_first_day()
    {
        new History().On(0, prior: 2500).Should().Be(new MaintenanceResult(2500, MaintenanceMethod.Initial, 0, 0, false, new AdaptiveMissing(5, 10, 14)));
        new History().Days(0, 4, _ => 80m, _ => 2400m).On(4, prior: 2500)!.Missing.Should().Be(new AdaptiveMissing(1, 6, 10));
    }

    [Fact]
    public void Fourteen_days_since_the_first_weigh_in_are_enough_and_rough()
    {
        var history = new History().Days(0, 14, _ => 80m, _ => 2400m);

        history.On(13, prior: 2500)!.Missing.Should().Be(new AdaptiveMissing(0, 0, 1), "the window ends yesterday");
        history.On(14, prior: 2400).Should().Be(new MaintenanceResult(2400, MaintenanceMethod.Adaptive, 14, 1m, true, Nothing));
    }

    [Fact]
    public void The_window_is_the_28_days_ending_yesterday()
    {
        // Days 0 to 9 at a very different intake fall outside the window and must not count; today (day 38) is ignored too.
        var history = new History().Days(0, 39, _ => 80m, d => d < 10 || d == 38 ? 5000m : 2400m);

        history.On(38, prior: 2400)!.TdeeKcal.Should().Be(2400);
    }

    [Fact]
    public void Without_a_prior_or_an_adaptive_estimate_there_is_nothing_to_return()
    {
        var history = new History().Days(0, 21, _ => 80m, _ => 2400m);

        history.On(21, prior: null).Should().BeNull();
        history.On(21, prior: null, lastAdaptive: 2450)!.Method.Should().Be(MaintenanceMethod.Adaptive);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(0, false)]
    [InlineData(6, false)]
    [InlineData(7, true)]
    [InlineData(30, true)]
    public void A_new_estimate_is_due_weekly(int? daysSinceLast, bool due)
    {
        var today = new DateOnly(2026, 3, 10);
        DateOnly? last = daysSinceLast is { } d ? today.AddDays(-d) : null;

        AdaptiveMaintenance.IsDue(last, today).Should().Be(due);
    }

    /// <summary>Runs one update a week from day 14, feeding each estimate into the next, as the app does.</summary>
    private static List<int> WeeklyUpdates(History history, int prior, int weeks)
    {
        var estimates = new List<int>();
        int? last = null;
        for (var week = 0; week < weeks; week++)
        {
            var result = history.On(14 + week * 7, prior, last, Math.Min(week, 8))!;
            result.Method.Should().Be(MaintenanceMethod.Adaptive);
            last = result.TdeeKcal;
            estimates.Add(result.TdeeKcal);
        }

        return estimates;
    }
}

public class GoalTargetsTests
{
    private static readonly DateOnly Today = new(2026, 10, 5);

    private static UserProfile Profile(Goal goal, decimal rate = 0, Sex? sex = Sex.Male) =>
        new() { Goal = goal, TargetRatePercentPerWeek = rate, Sex = sex, ProteinGramsPerKg = 2.0m };

    [Fact]
    public void Maintain_targets_the_maintenance_estimate() =>
        GoalTargets.Calculate(2500, Profile(Goal.Maintain), 80m, Today).Should().BeEquivalentTo(new { Kcal = (int?)2500, ProteinG = (int?)160, FloorApplied = false });

    [Fact]
    public void A_cut_subtracts_the_rate_times_trend_weight_in_kcal_per_day() =>
        // 80 kg * 0.5% = 0.4 kg/week * 7700 / 7 = 440 kcal/day
        GoalTargets.Calculate(2500, Profile(Goal.Cut, 0.5m), 80m, Today).Kcal.Should().Be(2060);

    [Fact]
    public void A_bulk_adds_it() =>
        // 80 kg * 0.25% = 0.2 kg/week = 220 kcal/day
        GoalTargets.Calculate(2500, Profile(Goal.Bulk, 0.25m), 80m, Today).Kcal.Should().Be(2720);

    [Theory]
    [InlineData(Sex.Male, 1800)]
    [InlineData(Sex.Female, 1500)]
    [InlineData(null, 1500)]
    public void The_target_never_goes_below_the_floor(Sex? sex, int floor)
    {
        // 1.0% of 90 kg is 990 kcal/day off a 2000 kcal maintenance.
        var target = GoalTargets.Calculate(2000, Profile(Goal.Cut, 1.0m, sex), 90m, Today);

        target.Kcal.Should().Be(floor);
        target.FloorApplied.Should().BeTrue();
    }

    [Fact]
    public void A_target_above_the_floor_is_left_alone() =>
        GoalTargets.Calculate(2300, Profile(Goal.Cut, 0.5m, Sex.Female), 60m, Today).Should().BeEquivalentTo(new { Kcal = (int?)1970, ProteinG = (int?)120, FloorApplied = false });

    [Fact]
    public void The_floor_applies_to_maintenance_too() =>
        GoalTargets.Calculate(1400, Profile(Goal.Maintain, sex: Sex.Female), 50m, Today).Should().BeEquivalentTo(new { Kcal = (int?)1500, ProteinG = (int?)100, FloorApplied = true });

    [Fact]
    public void A_cut_or_bulk_needs_a_trend_weight()
    {
        GoalTargets.Calculate(2500, Profile(Goal.Cut, 0.5m), null, Today).Should().BeEquivalentTo(new { Kcal = (int?)null, ProteinG = (int?)null, FloorApplied = false });
        GoalTargets.Calculate(2500, Profile(Goal.Maintain), null, Today).Should().BeEquivalentTo(new { Kcal = (int?)2500, ProteinG = (int?)null, FloorApplied = false });
    }

    [Fact]
    public void Macros_are_computed_from_the_target_after_the_floor()
    {
        var target = GoalTargets.Calculate(1400, Profile(Goal.Maintain, sex: Sex.Female), 50m, Today);

        target.Macros!.FiberMinG.Should().Be(25);
        target.Macros.SaturatedFatMaxG.Should().Be(17, "10% of 1,500 kcal / 9 = 16.7");
        target.ProteinG.Should().Be(target.Macros.ProteinAimG);
    }

    [Fact]
    public void Redoing_estimates_after_a_day_stops_counting_clears_its_pull_from_every_one_after_it()
    {
        var start = new DateOnly(2026, 3, 1);
        var weights = Enumerable.Range(0, 42).Select(i => new WeighIn(start.AddDays(i), 80)).ToList();
        var intake = Enumerable.Range(0, 42).ToDictionary(i => start.AddDays(i), i => i is >= 15 and <= 20 ? 800m : 2500m);
        DateOnly[] on = [start.AddDays(14), start.AddDays(21), start.AddDays(28), start.AddDays(35)];
        List<StoredEstimate> Weekly(IReadOnlyDictionary<DateOnly, decimal> eaten)
        {
            var stored = new List<StoredEstimate>();
            foreach (var day in on)
            {
                var result = AdaptiveMaintenance.Calculate(new(day, 2500, stored.LastOrDefault()?.TdeeKcal, weights, eaten, stored.Count))!;
                stored.Add(new(day, result.TdeeKcal, result.Method));
            }
            return stored;
        }

        var dragged = Weekly(intake);
        dragged[^1].TdeeKcal.Should().BeLessThan(2400);
        var counted = intake.Where(d => d.Value > 800).ToDictionary();

        var redone = AdaptiveMaintenance.Redo(dragged, start.AddDays(15), _ => 2500, weights, counted);
        redone.Select(r => r.On).Should().Equal(on[1..], "the first estimate never saw those days");
        redone.Should().OnlyContain(r => r.Result.TdeeKcal == 2500 && r.Result.Method == MaintenanceMethod.Adaptive);
        AdaptiveMaintenance.Redo(dragged, start.AddDays(15), _ => 2500, weights, intake).Select(r => r.Result.TdeeKcal)
            .Should().Equal(dragged.Skip(1).Select(e => e.TdeeKcal), "with the same days it gives the same estimates");
        AdaptiveMaintenance.Redo(dragged, on[^1], _ => 2500, weights, counted).Should().BeEmpty();
        AdaptiveMaintenance.Redo([new(on[0], 3000, MaintenanceMethod.Initial)], start, _ => 2500, weights, new Dictionary<DateOnly, decimal>())
            .Should().BeEmpty("a starting estimate used no logs");
    }
}
