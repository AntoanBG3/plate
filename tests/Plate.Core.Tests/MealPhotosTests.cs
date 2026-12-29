using FluentAssertions;
using Plate.Core.Nutrition;

namespace Plate.Core.Tests;

/// <summary>What Check foods shows for a photo, and "Edit text" reads again (SPEC 6.10).</summary>
public class MealPhotosTests
{
    private static ParsedFoodItem Item(string name, decimal grams, bool liquid = false) =>
        new(name, name, grams, FoodState.NotApplicable, null, null, new Per100g(100, 5, 10, 2), Liquid: liquid);

    [Fact]
    public void A_photo_is_described_as_a_person_would_have_typed_it()
    {
        MealPhotos.Describe([Item("пилешко филе", 179.6m), Item("айрян", 250, liquid: true)], bulgarian: true, 1000).Should().Be("180 г пилешко филе, 250 мл айрян");
        MealPhotos.Describe([Item("rice", 150), Item("ayran", 250, liquid: true)], bulgarian: false, 1000).Should().Be("150 g rice, 250 ml ayran");
        MealPhotos.Describe([], bulgarian: true, 1000).Should().BeEmpty();
    }

    [Fact]
    public void A_long_description_ends_after_a_whole_food() =>
        MealPhotos.Describe([Item("rice", 150), Item("chicken", 200)], bulgarian: false, 15).Should().Be("150 g rice");
}
