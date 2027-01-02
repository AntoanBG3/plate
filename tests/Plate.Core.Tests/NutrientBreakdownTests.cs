using FluentAssertions;
using Plate.Core.Domain;
using Plate.Core.Nutrition;

namespace Plate.Core.Tests;

public class NutrientBreakdownTests
{
    private static FoodLogEntry Entry(string name, decimal kcal = 100, decimal fat = 0, decimal? fiber = null) =>
        new() { Description = name, Kcal = kcal, FatG = fat, FiberG = fiber };

    private static IEnumerable<string> Names(IEnumerable<NutrientPart> parts) => parts.Select(p => p.Entry.Description);

    [Fact]
    public void The_largest_amount_comes_first_with_its_share_of_the_total()
    {
        var parts = NutrientBreakdown.Of([Entry("rice", fat: 1), Entry("cheese", fat: 30), Entry("eggs", fat: 9)], NutrientKind.Fat);

        Names(parts).Should().Equal("cheese", "eggs", "rice");
        parts.Select(p => p.Share).Should().Equal(0.75m, 0.225m, 0.025m);
    }

    [Fact]
    public void A_food_without_a_value_is_last_and_zero_is_a_value()
    {
        var parts = NutrientBreakdown.Of([Entry("unknown"), Entry("chicken", fiber: 0), Entry("oats", fiber: 10)], NutrientKind.Fiber);

        Names(parts).Should().Equal("oats", "chicken", "unknown");
        parts[0].Share.Should().Be(1, "only the known values make the total");
        (parts[1].Amount, parts[1].Share).Should().Be((0m, 0m));
        (parts[2].Amount, parts[2].Share).Should().Be((null, null));
    }

    [Fact]
    public void Equal_amounts_keep_the_order_they_were_logged_in() =>
        Names(NutrientBreakdown.Of([Entry("a", fat: 5), Entry("b", fat: 5), Entry("c", fat: 5)], NutrientKind.Fat)).Should().Equal("a", "b", "c");

    [Fact]
    public void A_day_without_any_of_it_has_no_shares() =>
        NutrientBreakdown.Of([Entry("water", kcal: 0)], NutrientKind.Kcal).Single().Share.Should().BeNull();

    [Theory]
    [InlineData(NutrientKind.Kcal, 1)]
    [InlineData(NutrientKind.Protein, 2)]
    [InlineData(NutrientKind.Carbs, 3)]
    [InlineData(NutrientKind.Fat, 4)]
    [InlineData(NutrientKind.Fiber, 5)]
    [InlineData(NutrientKind.SaturatedFat, 6)]
    public void Each_nutrient_reads_its_own_value(NutrientKind nutrient, int expected)
    {
        var entry = new FoodLogEntry { Kcal = 1, ProteinG = 2, CarbsG = 3, FatG = 4, FiberG = 5, SaturatedFatG = 6 };
        NutrientBreakdown.Of([entry], nutrient).Single().Amount.Should().Be(expected);
    }
}
