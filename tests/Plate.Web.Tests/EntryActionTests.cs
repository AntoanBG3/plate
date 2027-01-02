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
}
