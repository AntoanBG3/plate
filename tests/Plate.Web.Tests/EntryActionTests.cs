using System.Net;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Plate.Core.Domain;

namespace Plate.Web.Tests;

public class EntryActionTests(AppFixture host) : IClassFixture<AppFixture>
{
    private static readonly DateOnly Day = new(2026, 8, 1);

    private async Task<int[]> SeedAsync(string id)
    {
        await using var s = new UserScope(host.Db, id);
        foreach (var name in new[] { "Lunch", "Tea", "Bread" })
            await s.FoodLog.AddQuickAsync(Day, Meal.Lunch, name, 320, 10, 40, 12, null, null, default);
        return await s.Db.FoodLog.Select(e => e.Id).ToArrayAsync();
    }

    [Fact]
    public async Task Selection_is_atomic_scoped_and_retryable_and_one_undo_restores_every_deletion()
    {
        var (client, id) = await host.App.SignedInUserAsync();
        var (_, other) = await host.App.SignedInUserAsync();
        var mine = await SeedAsync(id);
        var theirs = await SeedAsync(other);
        var token = await AppFactory.TokenAsync(client, "/food");
        await using var db = host.Db.CreateContext(id);
        Task<HttpResponseMessage> Send(string operation, int[] ids, Guid? request = null, string date = "2026-07-31")
        {
            var fields = new Dictionary<string, string>
            {
                ["requestId"] = (request ?? Guid.NewGuid()).ToString(), ["operation"] = operation, ["day"] = "2026-08-01",
                ["date"] = date, ["meal"] = "Dinner",
            };
            for (int i = 0; i < ids.Length; i++) fields[$"ids[{i}]"] = ids[i].ToString();
            return AppFactory.PostAsync(client, "/food/entries/batch", token, fields);
        }

        foreach (var action in new[] { "move", "copy", "delete" })
            (await Send(action, [mine[0], theirs[0]])).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Send("move", mine, date: "2099-01-01")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var request = Guid.NewGuid();
        (await Send("copy", mine, request)).StatusCode.Should().Be(HttpStatusCode.Redirect);
        (await Send("copy", mine, request)).StatusCode.Should().Be(HttpStatusCode.Redirect);
        (await db.FoodLog.CountAsync()).Should().Be(6);
        (await db.FoodLog.CountAsync(e => e.Date == Day.AddDays(-1) && e.Meal == Meal.Dinner && e.Kcal == 320)).Should().Be(3);
        var deletion = Guid.NewGuid();
        for (var i = 0; i < 2; i++)
        {
            var response = await Send("delete", mine, deletion);
            response.StatusCode.Should().Be(HttpStatusCode.Redirect);
            (await client.GetStringAsync(response.Headers.Location!)).Should().Contain("/undo/entry/");
        }
        (await db.FoodLog.CountAsync()).Should().Be(3);
        var undo = $"/undo/entry/{mine[0]}?group={deletion}";
        (await AppFactory.PostAsync(client, undo, token)).StatusCode.Should().Be(HttpStatusCode.Redirect);
        (await db.FoodLog.CountAsync()).Should().Be(6);
        var later = Guid.NewGuid();
        (await Send("delete", mine[..2], later)).StatusCode.Should().Be(HttpStatusCode.Redirect);
        await AppFactory.PostAsync(client, undo, token);
        (await db.FoodLog.CountAsync()).Should().Be(4);
        await AppFactory.PostAsync(client, $"/undo/entry/{mine[0]}?group={later}", token);
        (await Send("move", mine)).StatusCode.Should().Be(HttpStatusCode.Redirect);
        (await db.FoodLog.CountAsync(e => e.Meal == Meal.Dinner)).Should().Be(6);
        (await db.FoodLogRequests.CountAsync()).Should().Be(4);
    }

    [Fact]
    public async Task Undoing_a_move_returns_each_entry_to_its_own_meal_unless_it_has_moved_on()
    {
        var (client, id) = await host.App.SignedInUserAsync();
        var (stranger, _) = await host.App.SignedInUserAsync();
        var mine = await SeedAsync(id);
        var token = await AppFactory.TokenAsync(client, "/food");
        await using var db = host.Db.CreateContext(id);
        await db.FoodLog.Where(e => e.Id == mine[1]).ExecuteUpdateAsync(p => p.SetProperty(e => e.Meal, Meal.Snack));
        async Task<string> MoveAsync(int[] ids, string day, string date, string meal)
        {
            var fields = new Dictionary<string, string> { ["requestId"] = Guid.NewGuid().ToString(), ["operation"] = "move", ["day"] = day, ["date"] = date, ["meal"] = meal };
            for (var i = 0; i < ids.Length; i++) fields[$"ids[{i}]"] = ids[i].ToString();
            var moved = await AppFactory.PostAsync(client, "/food/entries/batch", token, fields);
            moved.Headers.Location!.ToString().Should().Be($"/food?date={date}");
            var page = WebUtility.HtmlDecode(await client.GetStringAsync(moved.Headers.Location));
            return System.Text.RegularExpressions.Regex.Match(page, "data-undo-url=\"([^\"]+)\"").Groups[1].Value;
        }
        Task<List<(DateOnly, Meal)>> PlacesAsync() => db.FoodLog.AsNoTracking().OrderBy(e => e.Id).Select(e => new ValueTuple<DateOnly, Meal>(e.Date, e.Meal)).ToListAsync();
        var start = await PlacesAsync();

        var undo = await MoveAsync(mine, "2026-08-01", "2026-07-31", "Dinner");
        (await PlacesAsync()).Should().OnlyContain(p => p.Item1 == Day.AddDays(-1) && p.Item2 == Meal.Dinner);
        await AppFactory.PostAsync(stranger, undo, await AppFactory.TokenAsync(stranger, "/food"));
        (await PlacesAsync()).Should().OnlyContain(p => p.Item2 == Meal.Dinner, "someone else's Undo finds nothing");
        var back = await AppFactory.PostAsync(client, undo, token);
        back.Headers.Location!.ToString().Should().Be("/food?date=2026-08-01");
        (await PlacesAsync()).Should().Equal(start);

        undo = await MoveAsync(mine, "2026-08-01", "2026-08-01", "Dinner");
        await MoveAsync([mine[0]], "2026-08-01", "2026-08-01", "Breakfast");
        await AppFactory.PostAsync(client, undo, token);
        (await PlacesAsync()).Select(p => p.Item2).Should().Equal(Meal.Breakfast, Meal.Snack, Meal.Lunch);
        (await AppFactory.PostAsync(client, "/food/entries/move-back?day=2026-08-01&from=2026-08-01&meal=Dinner&ids=1", token)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}
