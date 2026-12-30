using FluentAssertions;
using Plate.Core.Nutrition;

namespace Plate.Core.Tests;

/// <summary>Which suggested foods were swapped for which (SPEC 12, Food).</summary>
public class FoodSwapsTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
    private static readonly SwapFood Plain = new(1, "Yogurt, plain, whole milk", new(61, 3.5m, 4.7m, 3.3m));
    private static readonly SwapFood Greek = new(2, "Yogurt, Greek, plain", new(97, 9, 4, 5));
    private static readonly SwapFood Skyr = new(3, "Skyr", new(63, 11, 4, 0.2m));
    private static readonly SwapFood Estimate = new(null, null, new(100, 1, 1, 1));

    private static FoodSwap Swap(SwapFood suggested, SwapFood saved, string user = "a", int hoursAgo = 0, int run = 1) => new(run, user, Noon.AddHours(-hoursAgo), "кисело мляко", suggested, saved);

    [Fact]
    public void The_same_pair_is_counted_over_all_accounts_and_the_most_frequent_comes_first()
    {
        var pairs = FoodSwaps.Group([Swap(Plain, Skyr), Swap(Plain, Greek, "a", 5, run: 7), Swap(Plain, Greek, "b", 2, run: 8), Swap(Plain, Greek, "b", 9, run: 9)]);

        pairs.Select(p => (p.Saved.Id, p.Times, p.People)).Should().Equal((2, 3, 2), (3, 1, 1));
        pairs[0].Swaps.Select(s => s.RunId).Should().Equal([8, 7, 9], "the newest is first");
    }

    [Fact]
    public void As_often_the_one_of_more_people_comes_first_then_the_latest()
    {
        var pairs = FoodSwaps.Group([
            Swap(Plain, Skyr, "a", 0), Swap(Plain, Skyr, "a", 1),
            Swap(Plain, Greek, "a", 8), Swap(Plain, Greek, "b", 9),
            Swap(Greek, Plain, "a", 6), Swap(Skyr, Plain, "a", 4)]);

        pairs.Select(p => (p.Suggested.Id, p.Saved.Id)).Should().Equal((1, 2), (1, 3), (3, 1), (2, 1));
    }

    [Fact]
    public void The_other_way_round_and_no_match_are_pairs_of_their_own()
    {
        FoodSwaps.Group([Swap(Plain, Greek), Swap(Greek, Plain), Swap(Estimate, Greek), Swap(Greek, Estimate)]).Should().HaveCount(4).And.OnlyContain(p => p.Times == 1);
        FoodSwaps.Group([]).Should().BeEmpty();
    }

    [Theory]
    [InlineData(ParseCorrection.MatchChanged, false, true)]
    [InlineData(ParseCorrection.MatchChanged | ParseCorrection.ValuesEdited | ParseCorrection.GramsChanged, false, true)]
    [InlineData(ParseCorrection.MatchChanged | ParseCorrection.ValuesEdited, true, false)] // cooked or raw, from before StateChanged existed
    [InlineData(ParseCorrection.StateChanged, true, false)]
    [InlineData(ParseCorrection.Removed, false, false)]
    [InlineData(ParseCorrection.GramsChanged, false, false)]
    public void Only_another_food_is_a_swap(ParseCorrection corrections, bool choseState, bool swapped) =>
        FoodSwaps.IsSwap(new SavedItemOutcome(corrections, true, choseState), Plain, Greek).Should().Be(swapped);

    [Fact]
    public void Another_row_of_the_same_food_is_no_swap()
    {
        var changed = new SavedItemOutcome(ParseCorrection.MatchChanged, true);
        SwapFood banana = new(4, "Bananas, raw", new(89, 1.1m, 22.8m, 0.3m)), other = new(5, "Banana", new(90, 1.1m, 22, 0.3m));

        FoodSwaps.IsSwap(changed, banana, other).Should().BeFalse();
        FoodSwaps.IsSwap(changed, banana, other with { Per100 = new(350, 4, 80, 2) }).Should().BeTrue("banana chips are another food");
        FoodSwaps.IsSwap(changed, Estimate, banana).Should().BeTrue("there was no match, and there is such a food");
        FoodSwaps.IsSwap(changed, banana, Estimate).Should().BeTrue();
    }
}
