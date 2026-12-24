using FluentAssertions;
using Plate.Core.Analysis;
using Plate.Core.Domain;
using Plate.Core.Training;

namespace Plate.Core.Tests;

/// <summary>BMI, basal metabolism (SPEC 5.13) and energy burned (SPEC 14.8), against values calculated by hand.</summary>
public class BodyIndicatorsTests
{
    [Theory]
    [InlineData(80.70, 180, 24.9)] // 80.70 / 3.24 = 24.907
    [InlineData(60, 165, 22.0)] // 60 / 2.7225 = 22.039
    [InlineData(80.87, 180, 25.0)] // 80.87 / 3.24 = 24.96
    [InlineData(100, 170, 34.6)] // 100 / 2.89 = 34.602
    public void Bmi_is_the_weight_over_the_square_of_the_height(double kg, int cm, double expected) =>
        BodyMassIndex.Of((decimal)kg, cm).Should().Be((decimal)expected);

    [Theory]
    [InlineData(18.4, BmiCategory.Underweight)]
    [InlineData(18.5, BmiCategory.Normal)]
    [InlineData(24.9, BmiCategory.Normal)]
    [InlineData(25.0, BmiCategory.Overweight)]
    [InlineData(29.9, BmiCategory.Overweight)]
    [InlineData(30.0, BmiCategory.Obesity1)]
    [InlineData(34.9, BmiCategory.Obesity1)]
    [InlineData(35.0, BmiCategory.Obesity2)]
    [InlineData(39.9, BmiCategory.Obesity2)]
    [InlineData(40.0, BmiCategory.Obesity3)]
    public void The_category_starts_exactly_at_its_limit(double bmi, BmiCategory expected) =>
        BodyMassIndex.Category((decimal)bmi).Should().Be(expected);

    [Fact]
    public void The_normal_weight_for_a_height_is_inside_the_normal_category()
    {
        // 18.5 × 3.24 = 59.94 and 24.9 × 3.24 = 80.676.
        BodyMassIndex.NormalWeight(180).Should().Be((59.9m, 80.7m));
        foreach (var cm in Enumerable.Range(140, 80))
        {
            var (from, to) = BodyMassIndex.NormalWeight(cm);
            BodyMassIndex.Category(BodyMassIndex.Of(from, cm)).Should().Be(BmiCategory.Normal);
            BodyMassIndex.Category(BodyMassIndex.Of(to, cm)).Should().Be(BmiCategory.Normal);
        }
    }

    [Theory]
    [InlineData(Sex.Male, 80.70, 180, 21, 1832)] // 807 + 1125 - 105 + 5
    [InlineData(Sex.Female, 60, 165, 30, 1320)] // 600 + 1031.25 - 150 - 161 = 1320.25
    [InlineData(Sex.Male, 120, 190, 45, 2168)] // 1200 + 1187.5 - 225 + 5 = 2167.5
    public void Basal_metabolism_follows_Mifflin_and_St_Jeor(Sex sex, double kg, int cm, int age, int expected) =>
        BasalMetabolism.MifflinStJeor(sex, (decimal)kg, cm, age).Should().Be(expected);

    [Theory]
    [InlineData(80.70, 58, 273)] // 3.5 × 80.70 × 58 / 60 = 273.04
    [InlineData(60, 90, 315)] // 3.5 × 60 × 1.5
    [InlineData(80, 0, 0)]
    [InlineData(80, -5, 0)]
    [InlineData(80, 240, 1120)] // 3.5 × 80 × 4
    [InlineData(80, 900, 1120)] // left open for 15 hours, counted as 4
    public void Energy_burned_is_MET_times_weight_times_hours(double kg, int minutes, int expected) =>
        EnergyBurned.Kcal((decimal)kg, TimeSpan.FromMinutes(minutes)).Should().Be(expected);
}
