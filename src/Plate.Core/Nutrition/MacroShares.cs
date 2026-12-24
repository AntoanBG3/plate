namespace Plate.Core.Nutrition;

/// <summary>The part of the calories that comes from each macronutrient, in % (SPEC 14.10).</summary>
public record MacroShares(decimal Protein, decimal Carbs, decimal Fat)
{
    public const int KcalPerGramOfProtein = 4;
    public const int KcalPerGramOfCarbs = 4;
    public const int KcalPerGramOfFat = 9;

    /// <summary>From grams. The three add up to 100, whatever the logged calories are. Null when there are no grams.</summary>
    public static MacroShares? Of(decimal proteinG, decimal carbsG, decimal fatG)
    {
        var (protein, carbs, fat) = (proteinG * KcalPerGramOfProtein, carbsG * KcalPerGramOfCarbs, fatG * KcalPerGramOfFat);
        var all = protein + carbs + fat;
        return all <= 0 ? null : new MacroShares(protein / all * 100, carbs / all * 100, fat / all * 100);
    }
}
