using FluentAssertions;
using Plate.Core.Domain;
using Plate.Web.Data.Seed;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Tests;

/// <summary>Stored food names with a look-alike letter from the other alphabet are fixed once (Phase 11).</summary>
public class MixedScriptFixupTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Mixed_names_are_fixed_and_the_seed_does_not_add_them_again()
    {
        await using var db = fixture.CreateContext(null);
        var food = new FoodItem { Name = "Картофен чипc Test", NameBg = "Картофен чипc Test", Brand = "Мousse Co", Source = FoodSource.Reference, KcalPer100g = 500, ProteinPer100g = 5, CarbsPer100g = 50, FatPer100g = 30 };
        db.FoodItems.Add(food);
        await db.SaveChangesAsync();
        var before = await db.FoodItems.IgnoreQueryFilters().CountAsync();

        await DataFixups.RunAsync(db, default);
        await BgFoodSeed.SeedAsync(db, BgFoodSeed.DefaultPath, default);

        db.ChangeTracker.Clear();
        var fixedFood = await db.FoodItems.IgnoreQueryFilters().SingleAsync(f => f.Id == food.Id);
        (fixedFood.Name, fixedFood.NameBg, fixedFood.Brand).Should().Be(("Картофен чипс Test", "Картофен чипс Test", "Mousse Co"));
        (await db.FoodItems.IgnoreQueryFilters().CountAsync()).Should().Be(before, "the seed found every food already there");
        (await db.FoodItems.IgnoreQueryFilters().Where(f => f.Barcode == "3800018644343").Select(f => f.Name).ToListAsync())
            .Should().ContainSingle().Which.Should().Be("Strawberry, banana, apple and carrot fruit mousse");
    }

    [Fact]
    public async Task HTML_codes_in_a_product_name_are_decoded_and_its_short_name_is_kept()
    {
        const string coded = "Кренвирши &quot;Тест&quot;", plain = "Кренвирши \"Тест\"";
        await using var db = fixture.CreateContext(null);
        var product = new FoodItem { Name = "Test &amp; frankfurters", NameBg = coded, Brand = "&quot;Тест&quot;", Source = FoodSource.OpenFoodFacts, KcalPer100g = 250 };
        var typed = new FoodItem { Name = coded, Source = FoodSource.Manual, KcalPer100g = 250 };
        db.FoodItems.AddRange(product, typed);
        await db.SaveChangesAsync();
        db.FoodShortNames.Add(new FoodShortName { FoodItemId = product.Id, Language = "bg", SourceName = coded, ShortName = "Кренвирши" });
        await db.SaveChangesAsync();

        (await DataFixups.RunAsync(db, default)).HtmlNames.Should().Be(2, "the product and its short name");
        (await DataFixups.RunAsync(db, default)).HtmlNames.Should().Be(0);

        db.ChangeTracker.Clear();
        var after = await db.FoodItems.IgnoreQueryFilters().SingleAsync(f => f.Id == product.Id);
        (after.Name, after.NameBg, after.Brand).Should().Be(("Test & frankfurters", plain, "\"Тест\""));
        (await db.FoodShortNames.SingleAsync(s => s.FoodItemId == product.Id)).SourceName.Should().Be(plain);
        (await db.FoodItems.IgnoreQueryFilters().SingleAsync(f => f.Id == typed.Id)).Name.Should().Be(coded, "only Open Food Facts names are changed");
    }

    [Fact]
    public async Task A_garbled_or_misspelt_USDA_name_stored_earlier_is_corrected()
    {
        const string name = "Pork, fresh, variety meats and by-products, leaf fat, raw";
        await using var db = fixture.CreateContext(null);
        await db.FoodItems.IgnoreQueryFilters().Where(f => f.Source == FoodSource.Usda && f.Name == name)
            .ExecuteUpdateAsync(s => s.SetProperty(f => f.NameBg, "Свинска мас (риза/буrelation), сурова"));

        await DataFixups.RunAsync(db, default);

        (await db.FoodItems.IgnoreQueryFilters().Where(f => f.Source == FoodSource.Usda && f.Name == name).Select(f => f.NameBg).ToListAsync())
            .Should().NotBeEmpty().And.AllBe("Свинска вътрешна мас, сурова");
    }
}
