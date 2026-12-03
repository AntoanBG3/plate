using FluentAssertions;
using Plate.Core.Nutrition;
using Plate.Web.Features.Food;

namespace Plate.Web.Tests;

/// <summary>Ground-meat counterpart scoring in <see cref="FoodMatcher.PlainCut"/> (feedback #14).</summary>
public class GroundMeatCounterpartTests
{
    private static FoodMatch Match(string name, string? nameBg = null) =>
        new(1, name, nameBg, null, 200, 20, 0, 12, 0, 4, null, false, false, 0.8);

    [Fact]
    public void Exact_lean_percent_crumbles_beats_other_fat_levels_and_unspecified()
    {
        var candidates = new[]
        {
            Match("Beef, ground, unspecified fat content, cooked", "Телешка кайма, сготвена"),
            Match("Beef, ground, 70% lean meat / 30% fat, crumbles, cooked, pan-browned", "Телешка кайма (70/30), запържена на тиган"),
            Match("Beef, ground, 80% lean meat / 20% fat, crumbles, cooked, pan-browned", "Телешка кайма (20% мазнини), надробена, запържена"),
            Match("Beef, ground, 93% lean meat / 7% fat, crumbles, cooked, pan-browned", "Телешка кайма (7% мазнини), надробена, запържена"),
        };

        var for80 = candidates.OrderByDescending(f => FoodMatcher.PlainCut(f, FoodState.Cooked, ground: true, leanPercent: 80)).First();
        var for93 = candidates.OrderByDescending(f => FoodMatcher.PlainCut(f, FoodState.Cooked, ground: true, leanPercent: 93)).First();
        var forUnspecified = candidates.OrderByDescending(f => FoodMatcher.PlainCut(f, FoodState.Cooked, ground: true, leanPercent: null)).First();

        for80.Name.Should().Contain("80% lean");
        for93.Name.Should().Contain("93% lean");
        forUnspecified.Name.Should().Be("Beef, ground, unspecified fat content, cooked");
    }

    [Fact]
    public void Standard_raw_ground_meat_beats_grass_fed_imported_and_additives()
    {
        var beef85 = new[]
        {
            Match("Beef, Australian, imported, grass-fed, ground, 85% lean / 15% fat, raw"),
            Match("Beef, ground, 85% lean meat / 15% fat, raw"),
        };
        beef85.OrderByDescending(f => FoodMatcher.PlainCut(f, FoodState.Raw, ground: true, leanPercent: 85)).First()
            .Name.Should().Be("Beef, ground, 85% lean meat / 15% fat, raw");

        var beefUnspecified = new[]
        {
            Match("Beef, grass-fed, ground, raw"),
            Match("Beef, ground, 70% lean meat / 30% fat, raw"),
            Match("Beef, ground, 80% lean meat / 20% fat, raw"),
            Match("Beef, ground, 97% lean meat / 3% fat, raw"),
        };
        beefUnspecified.OrderByDescending(f => FoodMatcher.PlainCut(f, FoodState.Raw, ground: true, leanPercent: null)).First()
            .Name.Should().Be("Beef, ground, 80% lean meat / 20% fat, raw");

        var chicken = new[]
        {
            Match("Chicken, ground, with additives, raw"),
            Match("Chicken, ground, raw"),
        };
        chicken.OrderByDescending(f => FoodMatcher.PlainCut(f, FoodState.Raw, ground: true, leanPercent: null)).First()
            .Name.Should().Be("Chicken, ground, raw");
    }
}
