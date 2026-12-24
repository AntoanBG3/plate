using FluentAssertions;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Xunit;

namespace Plate.Core.Tests;

/// <summary>SPEC 7: what Search and a scan offer for a food the account has never logged.</summary>
public class StartAmountTests
{
    [Theory]
    [InlineData(350, 80, 350)]
    [InlineData(null, 118, 118)]
    [InlineData(null, null, 100)]
    public void The_serving_comes_first_then_a_piece_then_100_g(int? serving, int? piece, int expected) =>
        StartAmount.For(serving, piece, FoodCategory.Fruit).Should().Be(expected);

    [Theory]
    [InlineData(FoodCategory.FatsAndOils, 15)]
    [InlineData(FoodCategory.NutsAndSeeds, 30)]
    [InlineData(FoodCategory.SaucesAndSpices, 30)]
    [InlineData(FoodCategory.SweetsAndSnacks, 100)]
    [InlineData(null, 100)]
    public void Oil_nuts_and_sauces_start_small(FoodCategory? category, int expected) =>
        StartAmount.For(null, null, category).Should().Be(expected);

    [Fact]
    public void A_known_serving_wins_over_the_category() =>
        StartAmount.For(125, null, FoodCategory.SaucesAndSpices).Should().Be(125);
}
