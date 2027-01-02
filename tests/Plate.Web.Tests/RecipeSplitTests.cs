using System.Net;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Plate.Core.Domain;
using Plate.Core.Nutrition;

namespace Plate.Web.Tests;

public class RecipeSplitTests(AppFixture host) : IClassFixture<AppFixture>
{
    [Fact]
    public async Task An_unloggable_ingredient_rolls_back_the_split_and_its_receipt()
    {
        var (client, id) = await host.App.SignedInUserAsync();
        await using var s = new UserScope(host.Db, id);
        var food = await RecipeTests.MusakaAsync(s);
        await s.FoodLog.AddAsync([new(new DateOnly(2026, 8, 1), Meal.Dinner, food.Name, 1, food.Per100(), food.Id, EntrySource.Search)], default);
        var original = await s.Db.FoodLog.SingleAsync();
        var url = $"/food/entries/{original.Id}";
        var token = await AppFactory.TokenAsync(client, url);
        var request = Guid.NewGuid();
        var response = await AppFactory.PostAsync(client, url + "/split", token, new() { ["requestId"] = request.ToString() });
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await s.Db.FoodLog.AsNoTracking().SingleAsync()).Id.Should().Be(original.Id);
        (await s.Db.FoodLogRequests.AnyAsync(r => r.RequestId == request)).Should().BeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Split_preserves_snapshot_values_and_links_and_undo_restores_the_original(bool cooked)
    {
        var (client, id) = await host.App.SignedInUserAsync();
        var (other, _) = await host.App.SignedInUserAsync();
        await using var s = new UserScope(host.Db, id);
        var food = await RecipeTests.MusakaAsync(s, cooked: cooked ? 1100 : null);
        var day = new DateOnly(2026, 8, 1);
        await s.FoodLog.AddAsync([new(day, Meal.Dinner, food.Name, cooked ? 550 : 665, food.Per100(), food.Id, EntrySource.Search)], default);
        var original = await s.Db.FoodLog.SingleAsync();
        var recipe = await s.Db.Recipes.Include(r => r.Ingredients).SingleAsync();
        var potato = recipe.Ingredients.OrderBy(i => i.SortOrder).First();
        potato.KcalPer100g = 80;
        await s.Db.SaveChangesAsync();
        var url = $"/food/entries/{original.Id}";
        var token = await AppFactory.TokenAsync(client, url);
        var request = new Dictionary<string, string> { ["requestId"] = Guid.NewGuid().ToString() };
        (await AppFactory.PostAsync(other, url + "/split", await AppFactory.TokenAsync(other, "/food"), request))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        for (var i = 0; i < 2; i++)
        {
            var response = await AppFactory.PostAsync(client, url + "/split", token, request);
            response.StatusCode.Should().Be(HttpStatusCode.Redirect);
            (await client.GetStringAsync(response.Headers.Location!)).Should().Contain($"/undo/entry/{original.Id}?group={request["requestId"]}");
        }
        var entries = await s.Db.FoodLog.AsNoTracking().OrderBy(e => e.Id).ToListAsync();
        entries.Should().OnlyContain(e => e.Meal == Meal.Dinner && e.Date == day);
        entries.Select(e => e.Grams).Should().Equal(400m, 250m, 15m);
        entries[0].Kcal.Should().Be(320);
        entries[0].FoodItemId.Should().Be(potato.FoodItemId).And.NotBeNull();
        entries[2].SaturatedFatG.Should().Be(2.3m);
        (await AppFactory.PostAsync(client, $"/undo/entry/{original.Id}?group={request["requestId"]}", token)).StatusCode.Should().Be(HttpStatusCode.Redirect);
        var restored = await s.Db.FoodLog.AsNoTracking().SingleAsync();
        restored.Id.Should().Be(original.Id);
        restored.Kcal.Should().Be(original.Kcal);
    }
}
