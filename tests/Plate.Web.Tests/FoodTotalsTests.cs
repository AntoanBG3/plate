using System.Net;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Core.Time;

namespace Plate.Web.Tests;

/// <summary>What fits the rest of the day, what a total is made of, and taking back an add (SPEC 5.10, 7).</summary>
public class FoodTotalsTests(AppFixture host) : IClassFixture<AppFixture>
{
    private static readonly DateOnly Today = UserClock.Today(DateTimeOffset.UtcNow, UserProfile.DefaultTimeZoneId);

    private static FoodLogEntry Entry(string userId, DateOnly date, string name, decimal kcal, decimal protein, decimal fat = 0, decimal? fiber = null, decimal grams = 100) => new()
    {
        UserId = userId, Date = date, Meal = Meal.Lunch, Description = name, Grams = grams, Kcal = kcal, ProteinG = protein, FatG = fat, FiberG = fiber,
        CreatedAt = DateTimeOffset.UtcNow.AddDays(date.DayNumber - Today.DayNumber),
    };

    /// <summary>A signed-in account with a calorie target, and what it logged.</summary>
    private async Task<(HttpClient Client, string Id)> AccountAsync(Func<string, IEnumerable<FoodLogEntry>> entries)
    {
        var (client, id) = await host.App.SignedInUserAsync();
        await using var db = host.Db.CreateContext(id);
        await db.Profiles.ExecuteUpdateAsync(p => p.SetProperty(x => x.Sex, Sex.Male).SetProperty(x => x.BirthYear, 1990).SetProperty(x => x.HeightCm, 180));
        db.Bodyweights.Add(new() { UserId = id, Date = Today, WeightKg = 80 });
        db.FoodLog.AddRange(entries(id));
        await db.SaveChangesAsync();
        return (client, id);
    }

    private static async Task<string> PageAsync(HttpClient client, string url) => WebUtility.HtmlDecode(await client.GetStringAsync(url));

    private static IEnumerable<string> Offered(string html) =>
        Regex.Matches(Regex.Match(html, "<details class=\"fd-card fd-fits.*?</details>", RegexOptions.Singleline).Value, "name=\"description\" value=\"([^\"]*)\"").Select(m => m.Groups[1].Value);

    [Fact]
    public async Task Todays_page_offers_the_accounts_own_recent_foods_that_fit_with_the_most_protein_first()
    {
        await AccountAsync(id => [Entry(id, Today.AddDays(-1), "Somebody else's steak", 300, 60)]);
        var (client, _) = await AccountAsync(id =>
        [
            Entry(id, Today.AddDays(-1), "Apple", 60, 0.3m), Entry(id, Today.AddDays(-2), "Skyr", 120, 22), Entry(id, Today.AddDays(-3), "Whole cake", 6000, 90, grams: 1500),
            Entry(id, Today.AddDays(-1), "Eggs", 150, 13), Entry(id, Today, "Eggs", 150, 13), Entry(id, Today.AddDays(-31), "Old tuna", 120, 28),
            Entry(id, Today.AddDays(-1), "Black coffee", 2, 0.2m),
        ]);

        Offered(await PageAsync(client, "/food")).Should().Equal("Skyr", "Apple");
        Offered(await PageAsync(client, $"/food?date={Today.AddDays(-1):yyyy-MM-dd}")).Should().BeEmpty("only today has calories left to eat");
    }

    [Fact]
    public async Task Nothing_is_offered_once_the_day_is_full_without_targets_or_with_the_feature_off()
    {
        var (full, _) = await AccountAsync(id => [Entry(id, Today.AddDays(-1), "Skyr", 120, 22), Entry(id, Today, "Feast", 8000, 200)]);
        Offered(await PageAsync(full, "/food")).Should().BeEmpty();

        var (hidden, hiddenId) = await AccountAsync(id => [Entry(id, Today.AddDays(-1), "Skyr", 120, 22)]);
        Offered(await PageAsync(hidden, "/food")).Should().Equal("Skyr");
        await using (var db = host.Db.CreateContext(hiddenId))
        {
            await db.Profiles.ExecuteUpdateAsync(p => p.SetProperty(x => x.HiddenFeatures, x => x.HiddenFeatures | HiddenFeatures.FitsLeft));
        }

        (await PageAsync(hidden, "/food")).Should().NotContain("fd-fits");

        var (untargeted, untargetedId) = await host.App.SignedInUserAsync();
        await using (var db = host.Db.CreateContext(untargetedId))
        {
            db.FoodLog.Add(Entry(untargetedId, Today.AddDays(-1), "Skyr", 120, 22));
            await db.SaveChangesAsync();
        }

        (await PageAsync(untargeted, "/food")).Should().NotContain("fd-fits");
    }

    [Fact]
    public async Task Each_total_lists_the_days_entries_largest_first_with_unknown_values_last()
    {
        var (client, _) = await AccountAsync(id =>
        [
            Entry(id, Today, "Rice", 300, 6, fat: 1, fiber: 2), Entry(id, Today, "Cheese", 400, 25, fat: 30), Entry(id, Today, "Beans", 300, 20, fat: 9, fiber: 15),
        ]);

        var html = await PageAsync(client, "/food");

        string Sheet(string nutrient) => html.Split("<div class=\"sheet fd-sheet\" id=\"made-of-").Single(part => part.StartsWith(nutrient + "\""));
        IEnumerable<string> Names(string nutrient) => Regex.Matches(Sheet(nutrient), "fd-entry-name\">([^<]*)<").Select(m => m.Groups[1].Value);
        Names("fat").Should().Equal("Cheese", "Beans", "Rice");
        Names("kcal").Should().Equal("Cheese", "Rice", "Beans");
        Names("fiber").Should().Equal("Beans", "Rice", "Cheese");
        Sheet("fat").Should().Contain("75%").And.Contain("23%").And.Contain("3%");
        Sheet("fiber").Should().Contain("no value");
        (await PageAsync(client, $"/food?date={Today.AddDays(-1):yyyy-MM-dd}")).Should().NotContain("made-of-", "an empty day has nothing to list");
    }

    [Fact]
    public async Task An_add_from_Recent_can_be_taken_back_until_the_entry_is_moved_or_by_someone_else()
    {
        var (client, id) = await AccountAsync(_ => []);
        var (stranger, _) = await AccountAsync(_ => []);
        await using var db = host.Db.CreateContext(id);
        var token = await AppFactory.TokenAsync(client, "/food");
        var day = Today.ToString("yyyy-MM-dd");
        async Task<string> AddAsync()
        {
            var response = await AppFactory.PostAsync(client, "/food/log-recent", token, new()
            {
                ["requestId"] = Guid.NewGuid().ToString(), ["date"] = day, ["meal"] = "Dinner", ["description"] = "Skyr", ["grams"] = "200",
                ["unit"] = "Grams", ["kcal"] = "60", ["protein"] = "11", ["carbs"] = "4", ["fat"] = "0.2",
            });
            var page = await PageAsync(client, response.Headers.Location!.ToString());
            page.Should().Contain("Added to dinner.");
            return Regex.Match(page, "data-undo-url=\"([^\"]*)\"").Groups[1].Value;
        }

        var undo = await AddAsync();
        await AppFactory.PostAsync(stranger, undo, await AppFactory.TokenAsync(stranger, "/food"));
        (await db.FoodLog.CountAsync()).Should().Be(1, "another account can't take it back");
        await AppFactory.PostAsync(client, undo, token);
        (await db.FoodLog.CountAsync()).Should().Be(0);

        undo = await AddAsync();
        await db.FoodLog.ExecuteUpdateAsync(p => p.SetProperty(e => e.Meal, Meal.Lunch));
        await AppFactory.PostAsync(client, undo, token);
        (await db.FoodLog.CountAsync()).Should().Be(1, "it was moved since, so a late tap leaves it");
    }

    [Theory]
    [InlineData("q=cheese")]
    [InlineData("q=сирене")]
    [InlineData("q=&category=FishAndSeafood")]
    public async Task The_search_can_put_the_most_protein_per_calorie_first(string search)
    {
        var (client, _) = await AccountAsync(_ => []);

        var html = await PageAsync(client, $"/food/add?date={Today:yyyy-MM-dd}&meal=Lunch&tab=search&{search}&sort=protein");

        var ratios = Regex.Matches(html, "data-per100=\"([\\d.]+),([\\d.]+)\" data-name")
            .Select(m => (Kcal: decimal.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), Protein: decimal.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture)))
            .Select(f => FoodMath.ProteinPer100Kcal(new Per100g(f.Kcal, f.Protein, 0, 0))).ToList();
        ratios.Should().HaveCount(20).And.BeInDescendingOrder();
        html.Should().Contain("<option value=\"protein\" selected=\"selected\">");
        if (!search.StartsWith("q=&"))
        {
            html.Should().Contain("&off=true&sort=protein", "Open Food Facts is searched with the same choice");
        }
    }
}
