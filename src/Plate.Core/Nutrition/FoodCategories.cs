using Plate.Core.Domain;

namespace Plate.Core.Nutrition;

/// <summary>The category of an Open Food Facts product, from the tags its contributors gave it (SPEC 14.4).</summary>
public static class FoodCategories
{
    private static readonly (FoodCategory Category, string Tags)[] Groups =
    [
        (FoodCategory.Meat, "meats-and-their-products sausages"),
        (FoodCategory.FishAndSeafood, "seafood"),
        (FoodCategory.DairyAndEggs, "dairies milks dairy-desserts eggs"),
        (FoodCategory.BreadAndGrains, "cereals-and-their-products cereal-flakes breads flours pastas rices starches"),
        (FoodCategory.Legumes, "legumes-and-their-products legume-flours canned-legumes baked-beans-in-tomato-sauce chickpeas green-peas hummus soy-milk-yogurts"),
        (FoodCategory.Vegetables, "vegetables-based-foods prepared-vegetables pickled-vegetables canned-sweet-corn chili-peppers olives potatoes potatoes-and-their-products strained-tomatoes"),
        (FoodCategory.Fruit, "fruits-based-foods fruit-based-foods canned-fruits"),
        (FoodCategory.NutsAndSeeds, "nuts-and-their-products mixed-nuts-and-dried-fruits oilseed-purees chia dried-coconuts hemp-seeds pumpkin-seeds-and-their-products sesame sunflower-seeds"),
        (FoodCategory.FatsAndOils, "fats vegetable-fats spreadable-fats sunflower-oils"),
        (FoodCategory.SweetsAndSnacks, "snacks desserts creamy-puddings sweeteners sweet-spreads syrups bars protein-bars biscuits-and-crackers crackers-appetizers cocoa-and-its-products crisps sweet-pastries-and-pies"),
        (FoodCategory.Drinks, "beverages coffee-drinks instant-beverages juices-and-nectars plant-based-milk-alternatives"),
        (FoodCategory.Dishes, "meals pizzas-pies-and-quiches prepared-salads sandwiches"),
        (FoodCategory.SaucesAndSpices, "condiments broths sauces"),
    ];

    private static readonly Dictionary<string, FoodCategory> ByTag = Groups
        .SelectMany(g => g.Tags.Split(' ').Select(tag => (Tag: "en:" + tag, g.Category)))
        .ToDictionary(t => t.Tag, t => t.Category);

    /// <summary>
    /// The tags go from the general to the specific ("en:snacks", "en:sweet-snacks", "en:bars"), so the last one known here
    /// decides. Null when none is.
    /// </summary>
    public static FoodCategory? FromTags(IEnumerable<string> tags)
    {
        FoodCategory? category = null;
        foreach (var tag in tags)
        {
            if (ByTag.TryGetValue(tag, out var known))
            {
                category = known;
            }
        }

        return category;
    }
}
