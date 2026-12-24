using System.Diagnostics;
using System.Globalization;
using Plate.Core.Analysis;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Web.Features.Menu;

namespace Plate.Web.Cli;

/// <summary>
/// <c>dotnet Plate.Web.dll menu compare</c>: the greedy algorithm of the sample menu next to the one by dynamic
/// programming (SPEC 14.9), by how close they come to the target, by time and by memory. Both choose from the same foods.
/// </summary>
public static class MenuCommand
{
    public const string Name = "menu";

    private const string Usage = "Usage: menu compare [--kcal 2168] [--protein 180] [--fat 67.5] [--menus 10] [--steps 5,4,3]";

    /// <summary>One way to make a menu, and its name in the table.</summary>
    private sealed record Algorithm(string Name, Func<int, List<MenuFood>, Menu> Create);

    /// <summary>What an algorithm did for all the menus together.</summary>
    private sealed record Result(Algorithm Algorithm, IReadOnlyList<Menu> Menus, double Milliseconds, double Megabytes);

    public static int Run(string[] args, TextWriter? output = null)
    {
        var o = output ?? Console.Out;
        // The defaults are the example person of the diploma.
        if (args.ElementAtOrDefault(1) != "compare"
            || Number(args, "--kcal", 2168) is not { } kcal
            || Number(args, "--protein", 180) is not { } protein
            || Number(args, "--fat", 67.5m) is not { } fat
            || Number(args, "--menus", 10) is not { } menus || menus is < 1 or > 1000 || menus != Math.Floor(menus)
            || Steps(CliArgs.Option(args, "--steps") ?? "5,4,3") is not { } steps)
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }

        var carbs = (kcal - 4 * protein - 9 * fat) / 4;
        if (kcal <= 0 || carbs < 0)
        {
            Console.Error.WriteLine("The protein and the fat are more than all the calories.");
            return 2;
        }

        var target = new MenuTarget(kcal, protein, carbs, fat);
        List<Algorithm> algorithms =
        [
            new("Greedy, 1 attempt", (number, foods) => MenuPlanner.Create(target, foods, number, attempts: 1)),
            new($"Greedy, {MenuPlanner.Attempts} attempts", (number, foods) => MenuPlanner.Create(target, foods, number)),
            .. steps.Select(step => new Algorithm(Text($"Dynamic, step {step:0.##}%"), (_, foods) => MenuOptimizer.Create(target, foods, (double)step / 100))),
        ];

        // A menu's number deals the foods to the meals, and then every algorithm gets the same ones.
        var table = MenuFoodTable.FromSeed();
        var dealt = Enumerable.Range(1, (int)menus).Select(number => MenuOptimizer.Deal(table, number)).ToList();
        var results = algorithms.Select(a => Measure(a, dealt)).ToList();

        o.WriteLine(Text($"Target: {kcal:0} kcal, {protein:0.#} g protein, {carbs:0.#} g carbs, {fat:0.#} g fat. Menus: {menus:0}."));
        o.WriteLine();
        o.WriteLine("How far from the target, on average (distance: the average and the worst one):");
        o.WriteLine($"{"",-20}{"kcal",8}{"protein",9}{"carbs",8}{"fat",8}{"distance",10}{"worst",9}");
        foreach (var r in results)
        {
            string Off(Func<Totals, decimal> value, decimal wanted) =>
                wanted <= 0 ? "-" : Text($"{r.Menus.Average(m => Math.Abs(value(m.Totals) - wanted)) / wanted * 100:0.0}%");
            var distances = r.Menus.Select(m => MenuPlanner.Distance(m.Totals, target)).ToList();
            o.WriteLine($"{r.Algorithm.Name,-20}{Off(t => t.Kcal, kcal),8}{Off(t => t.ProteinG, protein),9}{Off(t => t.CarbsG, carbs),8}{Off(t => t.FatG, fat),8}"
                        + Text($"{distances.Average(),10:0.0000}{distances.Max(),9:0.0000}"));
        }

        o.WriteLine();
        o.WriteLine("For one menu, on average:");
        o.WriteLine($"{"",-20}{"time",12}{"memory",12}");
        foreach (var r in results)
        {
            o.WriteLine(Text($"{r.Algorithm.Name,-20}{r.Milliseconds / dealt.Count,9:0.0} ms{r.Megabytes / dealt.Count,9:0.0} MB"));
        }

        // The first menu, to see what the numbers mean on a plate.
        foreach (var r in results)
        {
            var menu = r.Menus[0];
            o.WriteLine();
            o.WriteLine(Text($"Menu 1, {r.Algorithm.Name}: {menu.Totals.Kcal:0} kcal, {menu.Totals.ProteinG:0} g protein, {menu.Totals.CarbsG:0} g carbs, {menu.Totals.FatG:0} g fat"));
            foreach (var meal in menu.Meals)
            {
                o.WriteLine($"  {meal.Meal}: {string.Join(", ", meal.Items.Select(i => Text($"{i.Food.Name} {i.Grams:0} g")))}");
            }
        }

        return 0;
    }

    /// <summary>The memory is everything the algorithm asks for, also what is freed on the way.</summary>
    private static Result Measure(Algorithm algorithm, List<List<MenuFood>> dealt)
    {
        // Once without measuring, so that compiling the code isn't counted.
        algorithm.Create(1, dealt[0]);
        GC.Collect();
        var before = GC.GetAllocatedBytesForCurrentThread();
        var watch = Stopwatch.StartNew();
        var menus = dealt.Select((foods, i) => algorithm.Create(i + 1, foods)).ToList();
        watch.Stop();
        return new Result(algorithm, menus, watch.Elapsed.TotalMilliseconds, (GC.GetAllocatedBytesForCurrentThread() - before) / 1e6);
    }

    /// <summary>The option as a number, the usual one without it, or null when it isn't a number or is below zero.</summary>
    private static decimal? Number(string[] args, string name, decimal usual)
    {
        if (!args.Contains(name))
        {
            return usual;
        }

        return decimal.TryParse(CliArgs.Option(args, name), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    /// <summary>The steps in percent. Below 2% the tables take gigabytes.</summary>
    private static List<decimal>? Steps(string text)
    {
        var steps = text.Split(',').Select(s => decimal.TryParse(s, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var step) ? step : 0).ToList();
        return steps.All(s => s is >= 2 and <= 50) ? steps : null;
    }

    private static string Text(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
