using FluentAssertions;
using Plate.Core.Analysis;
using Plate.Core.Analytics;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Core.Training;

namespace Plate.Core.Tests;

/// <summary>
/// The example that runs through the diploma's written part (diploma/02-struktura-na-zapiskata.md): the demo account's
/// 29 daily weigh-ins and the figures calculated from them step by step, without this code, in diploma/izchisleniya.md. A change here has to be made in that table too.
/// </summary>
public class WorkedExampleTests
{
    private static readonly DateOnly Today = new(2027, 4, 29);

    private static readonly decimal[] Weights =
    [
        82.40m, 82.55m, 82.20m, 82.10m, 82.30m, 81.95m, 81.90m,
        82.05m, 81.80m, 81.75m, 81.90m, 81.60m, 81.50m, 81.65m,
        81.45m, 81.35m, 81.50m, 81.25m, 81.15m, 81.30m, 81.10m,
        81.05m, 80.95m, 81.10m, 80.85m, 80.80m, 80.90m, 80.75m,
        80.70m,
    ];

    private static readonly List<DayValue> WeighIns = Weights.Select((w, i) => new DayValue(Today.AddDays(i - 28), w)).ToList();

    [Fact]
    public void Body_mass_index_and_basal_metabolism()
    {
        BodyMassIndex.Of(80.70m, 180).Should().Be(24.9m); // 80.70 / 1.80²
        BodyMassIndex.Category(24.9m).Should().Be(BmiCategory.Normal);
        BasalMetabolism.MifflinStJeor(Sex.Male, 80.70m, 180, 21).Should().Be(1832); // 807 + 1125 - 105 + 5
    }

    [Fact]
    public void The_exponential_average_and_the_daily_need_calculated_from_it()
    {
        var trend = TrendWeight.On(WeighIns.Select(w => new WeighIn(w.Date, w.Value)), Today)!.Value;
        Math.Round(trend, 2).Should().Be(81.19m);
        // 1004.82 - 10.83 × 21 + 6.52 × 180 + 15.91 × 81.19
        Math.Round(Maintenance.Nasem2023(Sex.Male, ActivityLevel.Active, 21, 180, trend)).Should().Be(3243);
    }

    [Fact]
    public void The_need_calculated_from_food_and_weight_and_what_the_goal_leaves_of_it()
    {
        // The window is the 21 days before today: 2209.8 kcal a day on average while the trend fell by 1.013 kg in 20 days.
        var weighIns = WeighIns.Select(w => new WeighIn(w.Date, w.Value)).ToList();
        var intake = WeighIns.ToDictionary(w => w.Date, _ => 2209.8m);
        var need = AdaptiveMaintenance.Calculate(new MaintenanceInput(Today, PriorKcal: 2760, LastAdaptiveKcal: 2621, weighIns, intake))!;
        need.TdeeKcal.Should().Be(2615); // 0.7 × 2621 + 0.3 × (2209.8 + 1.013 × 7700 / 20)

        var profile = new UserProfile { Sex = Sex.Male, HeightCm = 180, BirthYear = 2006, Goal = Goal.Cut, TargetRatePercentPerWeek = 0.5m };
        var target = GoalTargets.Calculate(need.TdeeKcal, profile, TrendWeight.On(weighIns, Today), Today);
        target.Kcal.Should().Be(2168); // 2615 - 81.19 × 0.005 × 7700 / 7

        var menu = MenuTarget.From(target.Kcal!.Value, target.Macros!);
        (menu.ProteinG, menu.FatG, Math.Round(menu.CarbsG)).Should().Be((180m, 67.5m, 210m)); // (2168 - 4 × 180 - 9 × 67.5) / 4
    }

    [Fact]
    public void Mean_median_deviation_and_moving_average()
    {
        var summary = Statistics.Describe(Weights)!;
        (summary.Count, Math.Round(summary.Mean, 2), summary.Median, summary.Min, summary.Max).Should().Be((29, 81.51m, 81.50m, 80.70m, 82.55m));
        Math.Round(summary.StandardDeviation!.Value, 2).Should().Be(0.53m); // √(7.9583 / 28)
        Math.Round(Statistics.MovingAverage(WeighIns)[^1].Value, 2).Should().Be(80.86m); // 566.05 / 7
    }

    [Fact]
    public void The_regression_line_and_the_day_it_reaches_the_goal()
    {
        var forecast = GoalForecast.For(WeighIns, Today, Goal.Cut, 78);

        var line = forecast.Line!;
        (Math.Round(line.Intercept, 3), Math.Round(line.Slope, 4), Math.Round(line.R2, 2)).Should().Be((82.433m, -0.0614m, 0.96m));
        Math.Round(forecast.KgPerWeek!.Value, 2).Should().Be(-0.43m);
        // (82.433 - 78) / 0.0614 = 72.2, so on day 73; today is day 29.
        (forecast.Kind, forecast.Date).Should().Be((ForecastKind.Reaches, Today.AddDays(44)));
        forecast.Rough.Should().BeFalse();
    }

    [Fact]
    public void Energy_burned_and_the_estimated_maximum()
    {
        EnergyBurned.Kcal(80.70m, TimeSpan.FromMinutes(58)).Should().Be(273); // 3.5 × 80.70 × 58 / 60
        Math.Round(OneRepMax.Estimate(72.5m, 8)!.Value, 1).Should().Be(91.8m); // 72.5 × (1 + 8 / 30)
    }
}
