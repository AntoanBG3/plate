using Plate.Core.Domain;

namespace Plate.Core.Analysis;

/// <summary>
/// The basal metabolic rate: what the body uses in a day at complete rest (SPEC 14.7). It is shown to explain where the
/// daily need comes from. The calorie target doesn't use it, because the need is estimated directly (SPEC 5.5).
/// </summary>
public static class BasalMetabolism
{
    /// <summary>The equation of Mifflin and St Jeor (1990), in whole kcal per day.</summary>
    public static int MifflinStJeor(Sex sex, decimal weightKg, int heightCm, int ageYears)
    {
        var kcal = 10m * weightKg + 6.25m * heightCm - 5m * ageYears + (sex == Sex.Male ? 5m : -161m);
        return (int)Math.Round(kcal, MidpointRounding.AwayFromZero);
    }
}
