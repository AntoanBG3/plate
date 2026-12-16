using FluentAssertions;
using Plate.Core.Nutrition;
using Xunit;

namespace Plate.Core.Tests;

/// <summary>SPEC 7, Check foods: the grams are the one amount; the piece count follows them.</summary>
public class ReviewQuantityTests
{
    [Fact]
    public void One_cookie_of_50_g_is_one_piece_and_200_g_is_four()
    {
        ReviewQuantity.Units(50, 50).Should().Be(1);
        ReviewQuantity.Units(200, 50).Should().Be(4, "the count is read from the grams, never stored beside them");
        ReviewQuantity.Units(75, 50).Should().Be(1.5m);
        ReviewQuantity.Units(50, null).Should().BeNull("a food with no piece weight has no count");
    }

    [Theory]
    [InlineData(50, 1, 75)]     // 1 piece -> 1.5
    [InlineData(50, -1, 25)]    // 1 piece -> 0.5
    [InlineData(25, -1, 25)]    // half a piece is the least
    [InlineData(10, -1, 10)]    // already under half a piece: kept
    [InlineData(60, 1, 75)]     // 1.2 pieces go to the next half up or down
    [InlineData(60, -1, 50)]
    public void Pieces_step_by_half_a_piece(decimal grams, int direction, decimal expected) =>
        ReviewQuantity.Step(grams, 50, inUnits: true, direction).Should().Be(expected);

    [Fact]
    public void A_piece_step_past_3000_g_does_nothing() =>
        ReviewQuantity.Step(3000, 400, inUnits: true, 1).Should().Be(3000);

    [Theory]
    [InlineData(50, 1, 60)]
    [InlineData(47, 1, 50)]     // to the next 10 up or down
    [InlineData(47, -1, 40)]
    [InlineData(10, -1, 10)]    // 10 g is the least
    [InlineData(5, -1, 5)]      // a smaller amount is kept, not raised
    [InlineData(5, 1, 10)]
    [InlineData(2995, 1, 3000)]
    public void Grams_step_by_10(decimal grams, int direction, decimal expected) =>
        ReviewQuantity.Step(grams, 50, inUnits: false, direction).Should().Be(expected);

    [Fact]
    public void Without_a_piece_weight_a_piece_step_steps_grams() =>
        ReviewQuantity.Step(50, null, inUnits: true, 1).Should().Be(60);

    [Theory]
    [InlineData(2.75, 2.8)]
    [InlineData(9.94, 9.9)]
    [InlineData(10.4, 10)]
    [InlineData(232.5, 233)]
    public void Macros_have_one_decimal_under_10(decimal grams, decimal expected) =>
        ReviewQuantity.Macro(grams).Should().Be(expected);
}
