using System.Net;
using FluentAssertions;
using Plate.Web.Features;
using Plate.Web.Features.Training;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Plate.Web.Tests;

public class SwapExerciseTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private async Task<(UserScope S, int TemplateId, int SessionExerciseId, int InclineId)> StartedAsync()
    {
        var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var bench = await s.Db.Exercises.FirstAsync(e => e.Name == "Bench press");
        var incline = await s.Db.Exercises.FirstAsync(e => e.Name == "Incline dumbbell press");
        var template = await s.Templates.CreateAsync("Push", default);
        await s.Templates.AddExerciseAsync(template.Id, bench.Id, default);
        var item = (await s.Templates.GetAsync(template.Id, default)).Exercises[0];
        await s.Templates.UpdateExerciseAsync(item.Id, new TemplateExerciseInput(4, 6, 10, 2.5m, 150), default);
        var session = await s.Sessions.GetAsync((await s.Sessions.StartAsync(template.Id, default)).Id, default);
        return (s, template.Id, session.Exercises[0].Id, incline.Id);
    }

    [Fact]
    public async Task Swapping_keeps_the_slot_and_leaves_the_template_alone()
    {
        var (s, templateId, seId, inclineId) = await StartedAsync();
        await using var _ = s;

        await s.Sessions.SwapExerciseAsync(seId, inclineId, default);

        s.Db.ChangeTracker.Clear();
        var item = await s.Sessions.GetExerciseAsync(seId, default);
        (item.ExerciseId, item.WorkingSets, item.RepMin, item.RepMax, item.RestSeconds).Should().Be((inclineId, 4, 6, 10, 150));
        (await s.Templates.GetAsync(templateId, default)).Exercises[0].Exercise.Name.Should().Be("Bench press");
    }

    [Fact]
    public async Task Swapping_is_refused_once_a_set_is_logged()
    {
        var (s, _, seId, inclineId) = await StartedAsync();
        await using var _ = s;
        await s.Sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), seId, 40, 10, null, true, null), default);

        await s.Invoking(x => x.Sessions.SwapExerciseAsync(seId, inclineId, default)).Should().ThrowAsync<ValidationException>();
    }

    [Fact]
    public async Task Swapping_is_refused_while_a_deleted_set_can_still_be_undone()
    {
        var (s, _, seId, inclineId) = await StartedAsync();
        await using var _ = s;
        var set = await s.Sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), seId, 80, 8, null, false, null), default);
        await s.Sessions.DeleteSetAsync(set.Id, default);
        s.Db.ChangeTracker.Clear();

        // An undo after the swap would bring the bench set back under the new exercise.
        await s.Invoking(x => x.Sessions.SwapExerciseAsync(seId, inclineId, default)).Should().ThrowAsync<ValidationException>();
    }

    [Fact]
    public async Task Another_users_session_exercise_is_not_found()
    {
        var (s, _, seId, inclineId) = await StartedAsync();
        await using var _ = s;
        await using var other = new UserScope(fixture, await fixture.CreateUserAsync());

        await other.Invoking(x => x.Sessions.SwapExerciseAsync(seId, inclineId, default)).Should().ThrowAsync<NotFoundException>();
    }

    [Fact]
    public async Task Soft_nav_get_swap_with_logged_sets_redirects_instead_of_returning_plain_400()
    {
        using var app = new AppFactory(fixture);
        var (email, password) = await app.CreateUserAsync();
        var client = app.NewClient();
        await AppFactory.LoginAsync(client, email, password);
        var token = await AppFactory.TokenAsync(client, "/train");

        var start = await AppFactory.PostAsync(client, "/train/start", token, new());
        var sessionUrl = start.Headers.Location!.OriginalString;
        var sessionId = int.Parse(sessionUrl.Split('/').Last());

        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Plate.Web.Data.AppDbContext>();
        var bench = await db.Exercises.FirstAsync(e => e.Name == "Bench press");
        await AppFactory.PostAsync(client, $"/train/sessions/{sessionId}/exercises", token, new() { ["exerciseId"] = bench.Id.ToString() });
        var seId = await db.SessionExercises.IgnoreQueryFilters().Where(e => e.SessionId == sessionId).Select(e => e.Id).SingleAsync();
        await AppFactory.PostAsync(client, "/train/sets", token, new()
        {
            ["clientId"] = Guid.NewGuid().ToString(),
            ["sessionExerciseId"] = seId.ToString(),
            ["weightKg"] = "60",
            ["reps"] = "8",
            ["isWarmup"] = "false",
        });

        var req = new HttpRequestMessage(HttpMethod.Get, $"/train/session-exercises/{seId}/swap");
        req.Headers.Add("X-Gym-Nav", "1");
        req.Headers.Referrer = new Uri($"http://localhost{sessionUrl}");
        var response = await client.SendAsync(req);

        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
        response.Headers.Location!.OriginalString.Should().EndWith(sessionUrl);
    }
}
