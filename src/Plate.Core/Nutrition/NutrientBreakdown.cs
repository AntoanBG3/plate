using Plate.Core.Domain;

namespace Plate.Core.Nutrition;

public enum NutrientKind
{
    Kcal,
    Protein,
    Carbs,
    Fat,
    Fiber,
    SaturatedFat,
}

/// <summary>One entry's part of a day's total.</summary>
/// <param name="Amount">In kcal or grams; null when the food has no value for it, which isn't zero.</param>
/// <param name="Share">Of the day's known total, 0 to 1; null without an amount or a total.</param>
public record NutrientPart(FoodLogEntry Entry, decimal? Amount, decimal? Share);

/// <summary>What a day's total of one nutrient is made of (SPEC 5.10).</summary>
public static class NutrientBreakdown
{
    /// <summary>The entries with the largest amount first; those without a value come last. Equal ones keep their order.</summary>
    public static IReadOnlyList<NutrientPart> Of(IEnumerable<FoodLogEntry> entries, NutrientKind nutrient)
    {
        var parts = entries.Select(e => (Entry: e, Amount: AmountOf(e, nutrient))).ToList();
        var total = parts.Sum(p => p.Amount ?? 0);
        return parts
            .OrderByDescending(p => p.Amount is not null)
            .ThenByDescending(p => p.Amount)
            .Select(p => new NutrientPart(p.Entry, p.Amount, total > 0 ? p.Amount / total : null))
            .ToList();
    }

    private static decimal? AmountOf(FoodLogEntry e, NutrientKind nutrient) => nutrient switch
    {
        NutrientKind.Kcal => e.Kcal,
        NutrientKind.Protein => e.ProteinG,
        NutrientKind.Carbs => e.CarbsG,
        NutrientKind.Fat => e.FatG,
        NutrientKind.Fiber => e.FiberG,
        NutrientKind.SaturatedFat => e.SaturatedFatG,
        _ => throw new ArgumentOutOfRangeException(nameof(nutrient)),
    };
}
