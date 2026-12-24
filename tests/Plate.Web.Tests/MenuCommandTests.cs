using FluentAssertions;
using Plate.Web.Cli;
using Plate.Web.Features.Menu;

namespace Plate.Web.Tests;

/// <summary>The comparison of the two algorithms for the sample menu (SPEC 14.9).</summary>
public class MenuCommandTests
{
    private static string[] Run(params string[] args)
    {
        var output = new StringWriter();
        MenuCommand.Run(["menu", "compare", .. args], output).Should().Be(0);
        return output.ToString().ReplaceLineEndings("\n").Split('\n');
    }

    [Fact]
    public void The_results_for_the_example_person_are_the_ones_in_the_written_note()
    {
        // The table in diploma/02-struktura-na-zapiskata.md. Time and memory depend on the computer and are not checked.
        Run("--steps", "5").Should().ContainInOrder(
            "Target: 2168 kcal, 180 g protein, 210.1 g carbs, 67.5 g fat. Menus: 10.",
            "                        kcal  protein   carbs     fat  distance    worst",
            "Greedy, 1 attempt       0.5%    11.1%   11.1%    3.7%    0.2689   0.8483",
            "Greedy, 40 attempts     0.4%     1.0%    0.8%    0.6%    0.0316   0.0456",
            "Dynamic, step 5%        0.1%     0.3%    0.4%    0.1%    0.0101   0.0128",
            "Menu 1, Greedy, 1 attempt: 2146 kcal, 179 g protein, 216 g carbs, 70 g fat",
            "Menu 1, Dynamic, step 5%: 2170 kcal, 181 g protein, 211 g carbs, 67 g fat",
            "  Breakfast: Rye bread 35 g, Banana 120 g, Yogurt 200 g, Butter 10 g, Almonds 15 g, Peppers 100 g");
    }

    [Fact]
    public void The_target_and_the_number_of_menus_can_be_chosen()
    {
        // 1500 − 4 · 90 − 9 · 50 leaves 690 kcal, which are 172.5 g of carbs.
        var lines = Run("--kcal", "1500", "--protein", "90", "--fat", "50", "--menus", "1", "--steps", "10,7.5");
        lines[0].Should().Be("Target: 1500 kcal, 90 g protein, 172.5 g carbs, 50 g fat. Menus: 1.");
        lines.Where(l => l.StartsWith("Dynamic", StringComparison.Ordinal)).Select(l => l[..18].TrimEnd()).Should()
            .Equal("Dynamic, step 10%", "Dynamic, step 7.5%", "Dynamic, step 10%", "Dynamic, step 7.5%");
    }

    [Theory]
    [InlineData]
    [InlineData("other")]
    [InlineData("compare", "--kcal", "many")]
    [InlineData("compare", "--kcal")]
    [InlineData("compare", "--kcal", "-2000")]
    [InlineData("compare", "--kcal", "1000", "--protein", "300")]
    [InlineData("compare", "--menus", "0")]
    [InlineData("compare", "--menus", "1.5")]
    [InlineData("compare", "--steps", "0")]
    [InlineData("compare", "--steps", "5,x")]
    public void A_wrong_option_gives_an_error_and_no_results(params string[] args)
    {
        var output = new StringWriter();
        MenuCommand.Run(["menu", .. args], output).Should().Be(2);
        output.ToString().Should().BeEmpty();
    }

    [Fact]
    public void The_foods_have_the_values_of_the_seed()
    {
        var foods = MenuFoodTable.FromSeed();
        foods.Select(f => f.Name).Should().Equal(MenuFoodTable.Rows.Select(r => r.Name));
        foods.Should().OnlyContain(f => f.Per100.Kcal > 0 && f.PortionGrams > 0);
    }
}
