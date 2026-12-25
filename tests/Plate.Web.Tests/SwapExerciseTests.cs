using System.Net;
using FluentAssertions;
using Plate.Web.Features;
using Plate.Web.Features.Training;
using Plate.Web.Features.Undo;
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
        var row = await s.Db.Exercises.FirstAsync(e => e.Name == "Barbell row");
        var template = await s.Templates.CreateAsync("Push", default);
        await s.Templates.AddExerciseAsync(template.Id, bench.Id, default);
        await s.Templates.AddExerciseAsync(template.Id, row.Id, default);
        var item = (await s.Templates.GetAsync(template.Id, default)).Exercises[0];
        await s.Templates.UpdateExerciseAsync(item.Id, new TemplateExerciseInput(4, 6, 10, 150), default);
        var session = await s.Sessions.GetAsync((await s.Sessions.StartAsync(template.Id, default)).Id, default);
        return (s, template.Id, session.Exercises[0].Id, incline.Id);
    }

    private static async Task<List<(string Name, int Working, int Warmups, int Sets)>> SlotsAsync(UserScope s, int sessionExerciseId)
    {
        s.Db.ChangeTracker.Clear();
        var sessionId = (await s.Sessions.GetExerciseAsync(sessionExerciseId, default)).SessionId;
        return (await s.Sessions.GetAsync(sessionId, default)).Exercises
            .Select(e => (e.Exercise.Name, e.WorkingSets, e.WarmupSlots, e.Sets.Count)).ToList();
    }

    [Fact]
    public async Task Swapping_before_any_set_keeps_the_slot_and_leaves_the_template_alone()
    {
        var (s, templateId, seId, inclineId) = await StartedAsync();
        await using var _ = s;

        (await s.Sessions.SwapExerciseAsync(seId, inclineId, default)).SessionExerciseId.Should().Be(seId);

        s.Db.ChangeTracker.Clear();
        var item = await s.Sessions.GetExerciseAsync(seId, default);
        (item.ExerciseId, item.WorkingSets, item.RepMin, item.RepMax, item.RestSeconds).Should().Be((inclineId, 4, 6, 10, 150));
        (await s.Templates.GetAsync(templateId, default)).Exercises[0].Exercise.Name.Should().Be("Bench press");
    }

    [Fact]
    public async Task Swapping_after_sets_keeps_them_with_the_exercise_they_were_done_on()
    {
        var (s, templateId, seId, inclineId) = await StartedAsync();
        await using var _ = s;
        await s.Sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), seId, 40, 10, null, true, null), default);
        await s.Sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), seId, 80, 8, null, false, null), default);

        var (_, slot) = await s.Sessions.SwapExerciseAsync(seId, inclineId, default);

        slot.Should().NotBe(seId);
        (await SlotsAsync(s, seId)).Should().Equal(
            ("Bench press", 1, 1, 2),
            ("Incline dumbbell press", 3, 0, 0),
            ("Barbell row", 3, 0, 0));
        var added = await s.Sessions.GetExerciseAsync(slot, default);
        (added.RepMin, added.RepMax, added.WeightIncrementKg, added.RestSeconds).Should().Be((6, 10, 2.5m, 150));
        (await s.Templates.GetAsync(templateId, default)).Exercises.Select(e => e.Exercise.Name).Should().Equal("Bench press", "Barbell row");

        // A set the phone queued before the swap still arrives for the bench slot.
        await s.Sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), seId, 80, 7, null, false, null), default);
        (await SlotsAsync(s, seId))[0].Should().Be(("Bench press", 2, 1, 3));
    }

    [Fact]
    public async Task The_new_exercise_brings_its_own_weight_increase()
    {
        var (s, _, seId, inclineId) = await StartedAsync();
        await using var _ = s;
        await s.ExerciseSettings.SaveAsync(inclineId, null, null, 1m, default);

        await s.Sessions.SwapExerciseAsync(seId, inclineId, default);
        s.Db.ChangeTracker.Clear();
        (await s.Sessions.GetExerciseAsync(seId, default)).WeightIncrementKg.Should().Be(1m, "a swap before any set takes the new exercise's increase");

        var bench = await s.Db.Exercises.FirstAsync(e => e.Name == "Bench press");
        await s.Sessions.SwapExerciseAsync(seId, bench.Id, default);
        await s.Sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), seId, 80, 8, null, false, null), default);
        var (_, slot) = await s.Sessions.SwapExerciseAsync(seId, inclineId, default);

        s.Db.ChangeTracker.Clear();
        (await s.Sessions.GetExerciseAsync(seId, default)).WeightIncrementKg.Should().Be(2.5m, "the bench sets keep the profile's increase");
        (await s.Sessions.GetExerciseAsync(slot, default)).WeightIncrementKg.Should().Be(1m);
    }

    [Fact]
    public async Task Swapping_once_every_planned_set_is_done_plans_one_set_of_the_new_exercise()
    {
        var (s, _, seId, inclineId) = await StartedAsync();
        await using var _ = s;
        for (var i = 0; i < 4; i++)
        {
            await s.Sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), seId, 80, 8, null, false, null), default);
        }

        await s.Sessions.SwapExerciseAsync(seId, inclineId, default);

        (await SlotsAsync(s, seId)).Take(2).Should().Equal(("Bench press", 4, 0, 4), ("Incline dumbbell press", 1, 0, 0));
    }

    [Fact]
    public async Task Swapping_after_a_warm_up_alone_keeps_it_and_plans_every_set_of_the_new_exercise()
    {
        var (s, _, seId, inclineId) = await StartedAsync();
        await using var _ = s;
        await s.Sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), seId, 40, 10, null, true, null), default);

        await s.Sessions.SwapExerciseAsync(seId, inclineId, default);

        (await SlotsAsync(s, seId)).Take(2).Should().Equal(("Bench press", 0, 1, 1), ("Incline dumbbell press", 4, 0, 0));
    }

    [Fact]
    public async Task Undo_after_a_swap_brings_the_set_back_under_the_exercise_it_was_done_on()
    {
        var (s, _, seId, inclineId) = await StartedAsync();
        await using var _ = s;
        await s.Sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), seId, 80, 8, null, false, null), default);
        var deleted = await s.Sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), seId, 80, 6, null, false, null), default);
        await s.Sessions.DeleteSetAsync(deleted.Id, default);
        s.Db.ChangeTracker.Clear();

        await s.Sessions.SwapExerciseAsync(seId, inclineId, default);
        await s.Undo.RestoreAsync(UndoKind.Set, deleted.Id, default);

        (await SlotsAsync(s, seId)).Take(2).Should().Equal(("Bench press", 1, 0, 2), ("Incline dumbbell press", 3, 0, 0));
    }

    [Fact]
    public async Task A_deleted_set_alone_is_dropped_on_swap_so_undo_cant_put_it_under_the_new_exercise()
    {
        var (s, _, seId, inclineId) = await StartedAsync();
        await using var _ = s;
        var set = await s.Sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), seId, 80, 8, null, false, null), default);
        await s.Sessions.DeleteSetAsync(set.Id, default);
        s.Db.ChangeTracker.Clear();

        (await s.Sessions.SwapExerciseAsync(seId, inclineId, default)).SessionExerciseId.Should().Be(seId);

        await s.Invoking(x => x.Undo.RestoreAsync(UndoKind.Set, set.Id, default)).Should().ThrowAsync<NotFoundException>();
        (await SlotsAsync(s, seId))[0].Should().Be(("Incline dumbbell press", 4, 0, 0));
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
    public async Task The_swap_picker_opens_with_sets_logged_and_the_swap_focuses_the_new_slot()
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
        var incline = await db.Exercises.FirstAsync(e => e.Name == "Incline dumbbell press");
        await AppFactory.PostAsync(client, $"/train/sessions/{sessionId}/exercises", token, new() { ["exerciseIds"] = bench.Id.ToString() });
        var seId = await db.SessionExercises.IgnoreQueryFilters().Where(e => e.SessionId == sessionId).Select(e => e.Id).SingleAsync();
        await AppFactory.PostAsync(client, "/train/sets", token, new()
        {
            ["clientId"] = Guid.NewGuid().ToString(),
            ["sessionExerciseId"] = seId.ToString(),
            ["weightKg"] = "60",
            ["reps"] = "8",
            ["isWarmup"] = "false",
        });

        (await client.GetAsync($"/train/session-exercises/{seId}/swap")).StatusCode.Should().Be(HttpStatusCode.OK);
        var swap = await AppFactory.PostAsync(client, $"/train/session-exercises/{seId}/swap", token, new() { ["exerciseId"] = incline.Id.ToString() });

        swap.StatusCode.Should().Be(HttpStatusCode.Redirect);
        swap.Headers.Location!.OriginalString.Should().EndWith(sessionUrl);
        var newSlot = await db.SessionExercises.IgnoreQueryFilters().Where(e => e.SessionId == sessionId && e.ExerciseId == incline.Id).Select(e => e.Id).SingleAsync();
        (await (await client.GetAsync(sessionUrl)).Content.ReadAsStringAsync()).Should().Contain($"id=\"ex-{newSlot}\"");
    }
}
