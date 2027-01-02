using FluentAssertions;
using Plate.Core.Nutrition;

namespace Plate.Core.Tests;

public class FitsNowTests
{
    private static FitCandidate Food(int id, decimal kcal, decimal protein, bool today = false) => new(id, kcal, protein, today);

    private static IEnumerable<int> Ids(decimal kcalLeft, decimal proteinLeft, params FitCandidate[] recent) =>
        FitsNow.Pick(recent, kcalLeft, proteinLeft).Select(c => c.Id);

    [Fact]
    public void While_protein_is_left_the_food_with_the_most_of_it_comes_first() =>
        Ids(500, 45, Food(1, 200, 5), Food(2, 300, 40), Food(3, 450, 20)).Should().Equal(2, 3, 1);

    [Theory]
    [InlineData(0)]
    [InlineData(-12)]
    public void Once_protein_is_reached_the_Recent_order_decides(int proteinLeft) =>
        Ids(500, proteinLeft, Food(1, 200, 5), Food(2, 300, 40), Food(3, 450, 20)).Should().Equal(1, 2, 3);

    [Fact]
    public void A_food_over_what_is_left_is_left_out_and_one_exactly_at_it_fits() =>
        Ids(300, 45, Food(1, 301, 50), Food(2, 300.4m, 30), Food(3, 300.6m, 40)).Should().Equal(2);

    [Fact]
    public void A_food_logged_today_is_left_out() =>
        Ids(500, 45, Food(1, 200, 40, today: true), Food(2, 200, 10)).Should().Equal(2);

    [Fact]
    public void Nothing_is_offered_when_nothing_fits() => Ids(150, 45, Food(1, 151, 40)).Should().BeEmpty();

    [Theory]
    [InlineData(100, 1)]
    [InlineData(99, 0)]
    [InlineData(-50, 0)]
    public void Under_100_kcal_left_nothing_is_offered(int left, int expected) => Ids(left, 45, Food(1, 50, 5)).Should().HaveCount(expected);

    [Fact]
    public void Coffee_fits_anything_so_it_is_not_offered() => Ids(500, 0, Food(1, 2, 0.3m), Food(2, 10, 0)).Should().Equal(2);

    [Fact]
    public void Equal_protein_keeps_the_Recent_order_and_at_most_four_are_offered() =>
        Ids(500, 45, Food(5, 100, 10), Food(1, 100, 10), Food(4, 100, 10), Food(2, 100, 10), Food(3, 100, 10)).Should().Equal(5, 1, 4, 2);

    [Theory]
    [InlineData(165, 31, 18.79)]
    [InlineData(1, 0.12, 0)]
    [InlineData(0, 5, 0)]
    [InlineData(23, 2.9, 12.61)]
    public void Protein_per_100_kcal_ignores_traces(double kcal, double protein, double expected) =>
        FoodMath.ProteinPer100Kcal(new Per100g((decimal)kcal, (decimal)protein, 0, 0)).Should().BeApproximately((decimal)expected, 0.01m);
}
