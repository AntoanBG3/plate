using System.Net;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Plate.Core.Domain;
using Plate.Web.Data.Seed;

namespace Plate.Web.Tests;

/// <summary>The list of exercises and the page of each (SPEC 7, Train).</summary>
public class ExercisePagesTests(AppFixture host) : IClassFixture<AppFixture>
{
    private readonly PostgresFixture fixture = host.Db;
    private readonly AppFactory app = host.App;

    private static Task<int> IdAsync(UserScope s, string name) =>
        s.Db.Exercises.Where(e => e.Name == name && e.OwnerUserId == null).Select(e => e.Id).SingleAsync();

    private static async Task<string> TextAsync(HttpClient client, string path) =>
        WebUtility.HtmlDecode(await client.GetStringAsync(path));

    [Fact]
    public void Every_shared_exercise_has_a_description_and_no_other() =>
        ExerciseDescriptions.All.Keys.Should().Equal(ExerciseSeed.All().Select(e => e.Name));

    [Fact]
    public async Task The_list_leads_to_how_an_exercise_is_done()
    {
        var (client, userId) = await app.SignedInUserAsync();
        await using var s = new UserScope(fixture, userId);
        var id = await IdAsync(s, "Bench press");

        (await TextAsync(client, "/train")).Should().Contain("href=\"/train/exercises\"");
        (await TextAsync(client, "/train/exercises")).Should().Contain($"href=\"/train/exercises/{id}\"");
        (await TextAsync(client, $"/train/exercises/{id}")).Should()
            .Contain(ExerciseDescriptions.All["Bench press"]).And.Contain("Triceps, Shoulders")
            .And.Contain("https://www.youtube.com/results?search_query=Bench%20press%20exercise%20technique")
            .And.NotContain($"/settings/exercises/{id}", "the shared library can't be edited");
    }

    [Fact]
    public async Task An_own_exercise_has_no_description_even_with_the_name_of_a_shared_one()
    {
        var (client, userId) = await app.SignedInUserAsync();
        await using var s = new UserScope(fixture, userId);
        var own = await s.Exercises.CreateAsync("Landmine press", Muscle.Shoulders, Equipment.Barbell, [], false, default);
        // The library can get an exercise with the same name later.
        await s.Db.Exercises.Where(e => e.Id == own.Id).ExecuteUpdateAsync(e => e.SetProperty(x => x.Name, "Squat"));

        var page = await TextAsync(client, $"/train/exercises/{own.Id}");
        page.Should().NotContain("data-description").And.Contain($"href=\"/settings/exercises/{own.Id}\"");
    }

    [Fact]
    public async Task Someone_elses_exercise_is_not_found()
    {
        await using var other = new UserScope(fixture, await fixture.CreateUserAsync());
        var theirs = await other.Exercises.CreateAsync("Secret press", Muscle.Shoulders, Equipment.Barbell, [], false, default);
        var (client, _) = await app.SignedInUserAsync();

        (await client.GetAsync($"/train/exercises/{theirs.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await TextAsync(client, "/train/exercises")).Should().NotContain("Secret press");
    }

    [Fact]
    public async Task Back_only_goes_within_the_app()
    {
        var (client, userId) = await app.SignedInUserAsync();
        await using var s = new UserScope(fixture, userId);
        var id = await IdAsync(s, "Squat");

        (await TextAsync(client, $"/train/exercises/{id}?returnUrl=%2Ftrain%2Fsessions%2F5")).Should().Contain("href=\"/train/sessions/5\"");
        foreach (var outside in new[] { "https%3A%2F%2Fexample.com", "%2F%2Fexample.com" })
        {
            (await TextAsync(client, $"/train/exercises/{id}?returnUrl={outside}")).Should().NotContain("example.com");
        }
    }
}
