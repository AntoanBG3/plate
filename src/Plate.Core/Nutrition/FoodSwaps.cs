namespace Plate.Core.Nutrition;

/// <summary>One side of a swap: the food, its name and its values per 100 g.</summary>
/// <param name="Id">Null for an AI estimate or values of the user's own, which are no food in the database.</param>
public record SwapFood(int? Id, string? Name, Per100g Per100);

/// <summary>One suggested food that was saved as another.</summary>
/// <param name="Words">What was typed for it, or what a photo of the meal was read as.</param>
public record FoodSwap(int RunId, string UserId, DateTimeOffset At, string Words, SwapFood Suggested, SwapFood Saved, bool FromPhoto = false);

/// <summary>A pair of foods the matcher got wrong the same way, with each time it did, newest first.</summary>
public record SwappedFoods(SwapFood Suggested, SwapFood Saved, IReadOnlyList<FoodSwap> Swaps)
{
    public int Times => Swaps.Count;

    public int People => Swaps.Select(s => s.UserId).Distinct().Count();
}

public static class FoodSwaps
{
    /// <summary>
    /// Whether an item was saved as another food than the suggested one: not when only cooked or raw was answered, and not
    /// for another database row of the same food (<see cref="FoodEquivalence"/>), which changes nothing in the log.
    /// </summary>
    public static bool IsSwap(SavedItemOutcome item, SwapFood suggested, SwapFood saved) =>
        ParseCorrections.Effective(item).Corrections.HasFlag(ParseCorrection.MatchChanged)
        && suggested.Id != saved.Id
        && !(suggested.Id is not null && saved.Id is not null && FoodEquivalence.Same(suggested.Name, suggested.Per100, saved.Name, saved.Per100));

    /// <summary>The swaps by pair of foods: the most frequent first, then those of more people, then the latest.</summary>
    public static List<SwappedFoods> Group(IEnumerable<FoodSwap> swaps) =>
    [
        .. swaps.GroupBy(s => (s.Suggested.Id, s.Saved.Id))
            .Select(g => g.OrderByDescending(s => s.At).ToList())
            .Select(g => new SwappedFoods(g[0].Suggested, g[0].Saved, g))
            .OrderByDescending(g => g.Times).ThenByDescending(g => g.People).ThenByDescending(g => g.Swaps[0].At),
    ];
}
