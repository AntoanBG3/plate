using System.Net;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Plate.Core.Domain;

namespace Plate.Web.Tests;

public class FoodMoveTests(AppFixture host) : IClassFixture<AppFixture>
{
    private readonly AppFactory app = host.App;

    private static FormUrlEncodedContent Form(string token, params (string Name, string Value)[] fields) =>
        new(fields.Select(f => new KeyValuePair<string, string>(f.Name, f.Value))
            .Append(new("__RequestVerificationToken", token))
            .Append(new("requestId", Guid.NewGuid().ToString())));

    private static async Task<(HttpClient Client, string Token, int Id)> WithQuickEntryAsync(AppFactory app, string meal = "Breakfast", string description = "Oats")
    {
        var (client, _) = await app.SignedInClientAsync();
        var token = await AppFactory.TokenAsync(client, "/food");
        await client.PostAsync("/food/quick", Form(token, ("date", "2026-10-04"), ("meal", meal), ("description", description), ("kcal", "350"), ("protein", "15")));
        var day = await client.GetStringAsync("/food?date=2026-10-04");
        var id = int.Parse(Regex.Match(day, "/food/entries/(\\d+)").Groups[1].Value);
        return (client, token, id);
    }

    [Fact]
    public async Task Moving_an_entry_changes_its_meal_focuses_the_previous_meal_as_fallback_and_offers_undo()
    {
        var (client, token, id) = await WithQuickEntryAsync(app, meal: "Breakfast", description: "Morning bowl");

        var moved = await client.PostAsync($"/food/entries/{id}/move", Form(token, ("meal", "Dinner")));
        moved.StatusCode.Should().Be(HttpStatusCode.Redirect);
        moved.Headers.Location!.ToString().Should().Be("/food?date=2026-10-04");

        var after = await client.GetStringAsync(moved.Headers.Location!.ToString());
        after.Should().Contain("data-scroll-to=\"meal-breakfast\" data-scroll-fallback");
        after.Should().Contain($"data-undo-url=\"/food/entries/{id}/move?meal=Breakfast&amp;undo=true\"");
        after.Should().Contain("data-undo-text=\"Moved to dinner.\"");

        await using (var db = host.Db.CreateContext(null))
        {
            var entry = await db.FoodLog.IgnoreQueryFilters().SingleAsync(e => e.Id == id);
            entry.Meal.Should().Be(Meal.Dinner);
            entry.Kcal.Should().Be(350m);
            entry.ProteinG.Should().Be(15m);
            entry.Description.Should().Be("Morning bowl");
        }

        // Undo moves it straight back without offering a second Undo toast.
        var undone = await client.PostAsync($"/food/entries/{id}/move?meal=Breakfast&undo=true", Form(token));
        undone.StatusCode.Should().Be(HttpStatusCode.Redirect);
        var back = await client.GetStringAsync(undone.Headers.Location!.ToString());
        back.Should().NotContain("data-undo-url");

        await using (var db = host.Db.CreateContext(null))
        {
            var entry = await db.FoodLog.IgnoreQueryFilters().SingleAsync(e => e.Id == id);
            entry.Meal.Should().Be(Meal.Breakfast);
        }
    }

    [Fact]
    public async Task Saving_an_entry_in_a_different_meal_focuses_the_original_meal_as_fallback_and_offers_undo()
    {
        var (client, token, id) = await WithQuickEntryAsync(app, meal: "Breakfast", description: "Eggs");

        var saved = await client.PostAsync($"/food/entries/{id}/quick", Form(token, ("description", "Eggs"), ("kcal", "350"), ("protein", "15"), ("meal", "Dinner")));
        saved.StatusCode.Should().Be(HttpStatusCode.Redirect);
        var after = await client.GetStringAsync(saved.Headers.Location!.ToString());

        after.Should().Contain("data-scroll-to=\"meal-breakfast\" data-scroll-fallback");
        after.Should().NotContain("data-scroll-to=\"meal-dinner\"");
        after.Should().Contain($"data-undo-url=\"/food/entries/{id}/move?meal=Breakfast&amp;undo=true\"");
    }

    [Fact]
    public async Task Moving_with_an_invalid_meal_is_refused()
    {
        var (client, token, id) = await WithQuickEntryAsync(app, meal: "Dinner");

        using var request = new HttpRequestMessage(HttpMethod.Post, $"/food/entries/{id}/move") { Content = Form(token, ("meal", "99")) };
        request.Headers.Add("X-Gym-Nav", "1");
        var response = await client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Be("Choose a meal.");

        await using var db = host.Db.CreateContext(null);
        (await db.FoodLog.IgnoreQueryFilters().SingleAsync(e => e.Id == id)).Meal.Should().Be(Meal.Dinner);
    }

    [Fact]
    public async Task Another_user_cannot_move_someone_elses_entry()
    {
        var (_, _, id) = await WithQuickEntryAsync(app, meal: "Breakfast");
        var (other, _) = await app.SignedInClientAsync();
        var otherToken = await AppFactory.TokenAsync(other, "/food");

        var response = await other.PostAsync($"/food/entries/{id}/move", Form(otherToken, ("meal", "Dinner")));
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);

        await using var db = host.Db.CreateContext(null);
        (await db.FoodLog.IgnoreQueryFilters().SingleAsync(e => e.Id == id)).Meal.Should().Be(Meal.Breakfast);
    }

    [Fact]
    public async Task Deleting_a_workout_on_history_page_2_redirects_back_to_page_2()
    {
        var (client, email) = await app.SignedInClientAsync();
        int sessionId;
        await using (var db = host.Db.CreateContext(null))
        {
            var userId = await db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync();
            var session = new WorkoutSession { UserId = userId, StartedAt = DateTimeOffset.UtcNow.AddDays(-2), EndedAt = DateTimeOffset.UtcNow.AddDays(-2).AddHours(1) };
            db.Sessions.Add(session);
            await db.SaveChangesAsync();
            sessionId = session.Id;
        }

        var token = await AppFactory.TokenAsync(client, "/train/history");
        var deleted = await client.PostAsync($"/train/sessions/{sessionId}/delete", Form(token, ("page", "2")));

        deleted.StatusCode.Should().Be(HttpStatusCode.Redirect);
        deleted.Headers.Location!.ToString().Should().Be("/train/history?page=2");
    }
}
