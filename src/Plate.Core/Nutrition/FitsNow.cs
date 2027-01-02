namespace Plate.Core.Nutrition;

/// <summary>A Recent food at the amount logged last time.</summary>
public record FitCandidate(int Id, decimal Kcal, decimal ProteinG, bool LoggedToday);

/// <summary>Which Recent foods fit what is left of today's calories (SPEC 5.10).</summary>
public static class FitsNow
{
    public const int Count = 4;
    public const int MinKcalLeft = 100;

    /// <summary>Below this a food fits whatever is left (coffee, water), so offering it says nothing.</summary>
    public const int MinFoodKcal = 10;

    /// <param name="recent">In the Recent order, which decides once protein is reached and between equals.</param>
    /// <param name="kcalLeft">As the page shows it, in whole kcal.</param>
    public static IReadOnlyList<FitCandidate> Pick(IEnumerable<FitCandidate> recent, decimal kcalLeft, decimal proteinLeftG)
    {
        if (kcalLeft < MinKcalLeft)
        {
            return [];
        }

        var fitting = recent.Where(c => !c.LoggedToday && c.Kcal >= MinFoodKcal && Math.Round(c.Kcal) <= kcalLeft);
        return (proteinLeftG > 0 ? fitting.OrderByDescending(c => c.ProteinG) : fitting).Take(Count).ToList();
    }
}
