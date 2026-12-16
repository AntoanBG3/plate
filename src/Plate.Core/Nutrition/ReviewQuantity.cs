namespace Plate.Core.Nutrition;

/// <summary>
/// The amount on a Check foods card (SPEC 7). The grams (or ml) are the only stored amount; a count of pieces, packs or
/// servings is always derived from them and the weight of one, so the two can never disagree. site.js mirrors this.
/// </summary>
public static class ReviewQuantity
{
    public const decimal MaxGrams = 3000;
    public const decimal GramStep = 10;
    public const decimal UnitStep = 0.5m;

    /// <summary>How many pieces (packs, servings) the grams are, to one decimal; null without a weight for one.</summary>
    public static decimal? Units(decimal grams, decimal? unitGrams) =>
        unitGrams is { } w and > 0 ? Math.Round(grams / w, 1, MidpointRounding.AwayFromZero) : null;

    /// <summary>
    /// The grams after one tap of + (<paramref name="direction"/> 1) or − (-1): to the next half piece, or the next 10 g,
    /// in that direction (1.2 pieces go to 1.5 or 1; 47 g to 50 or 40). It never goes below one step (an amount already
    /// under it is kept) or above 3000 g (a tap that would pass it does nothing in pieces and stops at 3000 in grams).
    /// </summary>
    public static decimal Step(decimal grams, decimal? unitGrams, bool inUnits, int direction)
    {
        var dir = Math.Sign(direction);
        if (inUnits && unitGrams is { } w and > 0)
        {
            var units = Next(grams / w, UnitStep, dir);
            if (units < UnitStep)
            {
                return grams < UnitStep * w ? grams : Math.Round(UnitStep * w, 1, MidpointRounding.AwayFromZero);
            }

            var next = Math.Round(units * w, 1, MidpointRounding.AwayFromZero);
            return next > MaxGrams ? grams : next;
        }

        var g = Next(grams, GramStep, dir);
        if (g < GramStep)
        {
            return grams < GramStep ? grams : GramStep;
        }

        return Math.Min(MaxGrams, g);
    }

    private static decimal Next(decimal value, decimal step, int dir) =>
        dir > 0 ? (Math.Floor(value / step) + 1) * step : (Math.Ceiling(value / step) - 1) * step;

    /// <summary>A macro as the card shows it: one decimal under 10 g, whole grams from 10.</summary>
    public static decimal Macro(decimal grams) =>
        grams < 10 ? Math.Round(grams, 1, MidpointRounding.AwayFromZero) : Math.Round(grams, 0, MidpointRounding.AwayFromZero);
}
