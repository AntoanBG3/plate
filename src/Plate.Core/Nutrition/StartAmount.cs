using Plate.Core.Domain;

namespace Plate.Core.Nutrition;

/// <summary>The amount a food is offered at while the account has never logged it (SPEC 7).</summary>
public static class StartAmount
{
    /// <summary>
    /// The food's serving, else one piece, else 100 g, or a spoonful or handful for the kinds of food nobody eats 100 g of.
    /// Those are USDA's food survey (FNDDS 2021-2023) rounded: when a person names a food and no quantity, it takes a
    /// median 14 g of fats and oils, and 28 g of nuts and seeds and of sauces and spices.
    /// </summary>
    public static decimal For(decimal? serving, decimal? piece, FoodCategory? category) =>
        serving ?? piece ?? category switch
        {
            FoodCategory.FatsAndOils => 15,
            FoodCategory.NutsAndSeeds or FoodCategory.SaucesAndSpices => 30,
            _ => 100,
        };
}
