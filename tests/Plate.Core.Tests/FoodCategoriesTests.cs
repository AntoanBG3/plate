using FluentAssertions;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Xunit;

namespace Plate.Core.Tests;

/// <summary>The category of an Open Food Facts product from its tags (SPEC 14.4). The tags are of real products, in the database's own order.</summary>
public class FoodCategoriesTests
{
    [Theory]
    [InlineData("en:dairies en:fermented-foods en:fermented-milk-products en:yogurts", FoodCategory.DairyAndEggs)]
    [InlineData("en:meats-and-their-products en:meats en:prepared-meats en:sausages", FoodCategory.Meat)]
    [InlineData("en:seafood en:fishes-and-their-products en:fishes en:canned-fishes", FoodCategory.FishAndSeafood)]
    [InlineData("en:beverages-and-beverages-preparations en:beverages en:carbonated-drinks", FoodCategory.Drinks)]
    public void A_general_tag_is_enough(string tags, FoodCategory category) =>
        FoodCategories.FromTags(tags.Split(' ')).Should().Be(category);

    [Theory]
    // An oil, although it is made from seeds.
    [InlineData("en:fats en:vegetable-fats en:sunflower-seeds en:sunflower-oils", FoodCategory.FatsAndOils)]
    // A snack, although it is bread as well.
    [InlineData("en:snacks en:salty-snacks en:cereals-and-their-products en:breads en:crackers-appetizers en:pretzel", FoodCategory.SweetsAndSnacks)]
    // A dish, although it is of beans.
    [InlineData("en:legumes-and-their-products en:legumes en:meals en:soups", FoodCategory.Dishes)]
    // A sauce, although it is of tomatoes.
    [InlineData("en:vegetables-based-foods en:tomatoes-and-their-products en:sauces en:tomato-sauces", FoodCategory.SaucesAndSpices)]
    public void The_last_tag_the_app_knows_decides(string tags, FoodCategory category) =>
        FoodCategories.FromTags(tags.Split(' ')).Should().Be(category);

    [Theory]
    [InlineData("")]
    [InlineData("en:groceries bg:Лютеница")]
    [InlineData("dairies")]
    public void Tags_the_app_does_not_know_give_no_category(string tags) =>
        FoodCategories.FromTags(tags.Split(' ')).Should().BeNull();
}
