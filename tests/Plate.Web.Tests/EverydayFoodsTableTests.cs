using FluentAssertions;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Web.Data.Seed;
using Plate.Web.Features.Food;

namespace Plate.Web.Tests;

/// <summary>The everyday words (Data/Seed/everyday-foods.csv, SPEC 6.1) and when an item is just one of them.</summary>
public class EverydayFoodsTableTests
{
    private static ParsedFoodItem Item(string english, string original, FoodState state = FoodState.NotApplicable, string? preparation = null) =>
        new(english, original, 100, state, preparation, null, new Per100g(999, 0, 0, 0));

    [Fact]
    public void Every_word_leads_to_its_own_row_and_to_no_other()
    {
        EverydayFoods.Rows.Should().NotBeEmpty();
        var owners = EverydayFoods.Rows
            .SelectMany(row => row.English.Concat(row.Bulgarian).SelectMany(EverydayFoods.Keys).Distinct().Select(key => (key, row)))
            .GroupBy(x => x.key).Where(g => g.Count() > 1).Select(g => g.Key);
        owners.Should().BeEmpty("a word means one food");
        foreach (var row in EverydayFoods.Rows)
        {
            row.English.Should().NotBeEmpty();
            row.English.Concat(row.Bulgarian).Should().OnlyContain(word => EverydayFoods.Find(word) == row);
        }
    }

    [Fact]
    public void Every_USDA_food_is_in_the_seed_and_a_food_from_the_private_reference_list_has_a_stand_in()
    {
        var usda = File.ReadLines(UsdaSeed.DefaultPath).Skip(1).Select(l => UsdaSeed.ParseCsvLine(l)[1]).ToHashSet();
        foreach (var name in EverydayFoods.Rows.SelectMany(r => r.Foods).Where(f => f.Source == FoodSource.Usda))
        {
            usda.Should().Contain(name.Name);
        }

        EverydayFoods.Rows.Select(r => r.Fallback).OfType<SharedFoodName>().Should().OnlyContain(f => f.Source == FoodSource.Usda);
        // USDA has nothing close to these three, so without the reference list the ranking decides as before. The dishes
        // from tools/foods/common-dishes.csv are in the public seed, so every install has them.
        var inSeed = File.ReadLines(BgFoodSeed.DefaultPath).Skip(1).Select(l => UsdaSeed.ParseCsvLine(l)).Where(f => f[0] == "generic").Select(f => f[2]).ToHashSet();
        EverydayFoods.Rows.Where(r => r.Food is { Source: FoodSource.Reference } food && r.Fallback is null && !inSeed.Contains(food.Name)).Select(r => r.Bulgarian[0])
            .Should().BeEquivalentTo("кашкавал", "айрян", "лютеница");
    }

    [Fact]
    public void Cooked_foods_say_so_and_the_others_do_not()
    {
        foreach (var row in EverydayFoods.Rows.Where(r => r.Cooked is not null))
        {
            if (row.English[0] != "cocoa") FoodStates.FromName(row.Cooked!.Value.Name).Should().Be(FoodState.Cooked, row.English[0]); // cocoa's is the drink
            FoodStates.FromName(row.Food!.Value.Name).Should().NotBe(FoodState.Cooked, "{0} read as raw needs its food", row.English[0]);
        }

        EverydayFoods.Rows.Where(r => r.Vague).Should().OnlyContain(r => !r.Foods.Any(), "a vague word has no food");
    }

    [Theory]
    [InlineData("домати", "tomato")]
    [InlineData("Домат", "tomato")]
    [InlineData("яйца", "egg")]
    [InlineData("пилета", "chicken")]
    [InlineData("хлебчета", "bread roll")]
    [InlineData("наденички", "sausage")]
    [InlineData("potatoes", "potato")]
    [InlineData("Strawberries", "strawberry")]
    [InlineData("peaches", "peach")]
    [InlineData("milk, whole", "milk")]
    [InlineData("супи", "soup")]
    [InlineData("натурален шоколад", "dark chocolate")]
    [InlineData("домашна питка", null)] // the matcher looks for a home-made one first
    [InlineData("chocolate milk", null)] // not milk chocolate
    [InlineData("пиле с ориз", null)]
    [InlineData("мляко 1,5%", null)]
    [InlineData("", null)]
    public void A_word_is_found_in_any_number_or_ending(string word, string? row) =>
        (EverydayFoods.Find(word)?.English[0]).Should().Be(row);

    [Fact]
    public void A_home_made_word_is_the_same_in_every_form_and_place()
    {
        foreach (var row in EverydayFoods.Rows)
        {
            foreach (var word in row.English.Concat(row.Bulgarian).Where(w => EverydayFoods.Plain(w) != w))
            {
                var plain = EverydayFoods.Plain(word);
                foreach (var form in new[] { "homemade", "home-made", "Home made", "домашен", "домашния", "домашна", "домашната", "домашно", "домашното", "домашни", "домашните" })
                {
                    new[] { $"{form} {plain}", $"{plain} {form}", $"{plain}, {form}" }.Should().OnlyContain(name => EverydayFoods.Find(name) == row);
                }
            }
        }

        EverydayFoods.Find("домашното чили")!.Vague.Should().BeTrue();
        EverydayFoods.Find("drink, cocoa, homemade").Should().Be(EverydayFoods.Find("homemade cocoa drink")).And.NotBeNull();
    }

    [Theory]
    [InlineData("домашна питка", "питка")]
    [InlineData("Домашни яйца", "яйца")]
    [InlineData("eggs, home-made", "eggs")]
    [InlineData("Натурално кисело мляко", "кисело мляко")]
    [InlineData("натурален шоколад с лешници", "натурален шоколад с лешници")] // dark chocolate
    [InlineData("домашен шоколад", "шоколад")]
    [InlineData("домашно", "домашно")]
    [InlineData("наденица", "наденица")]
    public void Home_made_and_natural_are_left_out_of_a_plain_name(string name, string plain) =>
        EverydayFoods.Plain(name).Should().Be(plain);

    [Theory]
    // The same row, the reading of Latin letters, or English that only has the food's own words.
    [InlineData("bread", "хляб", "bread")]
    [InlineData("bread, white", "хляб", "bread")]
    [InlineData("yogurt", "kiselo mlyako", "yogurt")]
    [InlineData("whole cow's milk", "мляко", "milk")]
    [InlineData("chicken breast, skinless", "пилешки гърди", "chicken breast")]
    [InlineData("white rice, cooked", "ориз", "rice")]
    // "tomato puree" is passata to some and concentrate to others, so the other name decides.
    [InlineData("tomato puree", "доматено пюре", "tomato paste")]
    [InlineData("tomato puree", "пасирани домати", "passata")]
    [InlineData("tomato puree", "tomato puree", null)]
    [InlineData("", "хляб", "bread")]
    [InlineData("bread", "", "bread")]
    // A word more in what was typed: a brand, a variety, a cut, a fat level, a state.
    [InlineData("bread", "хляб добруджа", null)]
    [InlineData("milk", "мляко верея", null)]
    [InlineData("milk", "прясно мляко 1.5%", null)]
    [InlineData("chicken", "пилешко с кожа", null)]
    [InlineData("scrambled eggs", "бъркани яйца", null)]
    [InlineData("smoked ham", "smoked ham", null)]
    // Unless the table has that state as a food of its own.
    [InlineData("boiled eggs", "варени яйца", "boiled egg")]
    [InlineData("fried eggs", "пържени яйца", "fried egg")]
    [InlineData("poached egg", "поширано яйце", "poached egg")]
    // A word more in the English: the parser knows something the word alone doesn't say.
    [InlineData("soy milk", "мляко", null)]
    [InlineData("milk, 2% fat", "мляко", null)]
    [InlineData("milk, whole, 3.6% fat", "мляко", "milk")]
    [InlineData("yogurt, plain, 3.6% fat", "кисело мляко", "yogurt")]
    [InlineData("beef fat", "телешко", null)]
    [InlineData("potato skins", "potatoes", null)]
    [InlineData("duck, skinless", "патешко", "duck")]
    [InlineData("veal", "телешко месо", "beef")]
    [InlineData("noodles", "noodles", null)]
    [InlineData("chicken wings", "пилешко", null)]
    [InlineData("fried potatoes", "картофи", null)]
    [InlineData("tuna salad", "салата", null)]
    [InlineData("lettuce", "салата", null)]
    // A generic oil name beside another food leaves that food; an unspecified oil keeps its own rule.
    [InlineData("vegetable oil", "масло", "butter")]
    [InlineData("oil", "олио", null)]
    [InlineData("vegetable oil", "vegetable oil", null)]
    public void The_two_names_decide_together(string english, string original, string? row) =>
        (EverydayFoods.For(Item(english, original))?.English[0]).Should().Be(row);

    [Theory]
    [InlineData("нарязан", true)]
    [InlineData("finely chopped", true)]
    [InlineData("пържени", false)]
    [InlineData("grated, fried", false)]
    [InlineData("ситно", false)]
    public void A_preparation_turns_the_default_off_unless_it_is_only_a_cut(string preparation, bool applies) =>
        (EverydayFoods.For(Item("potato", "картофи", preparation: preparation)) is not null).Should().Be(applies);
}
