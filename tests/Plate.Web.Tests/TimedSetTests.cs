using System.Net;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Plate.Core.Domain;
using Plate.Core.Training;
using Plate.Web.Features;
using Plate.Web.Features.Analytics;
using Plate.Web.Features.Training;

namespace Plate.Web.Tests;

/// <summary>Sets held for a time, and the RPE field (SPEC 5.1 and 7).</summary>
public class TimedSetTests(AppFixture host) : IClassFixture<AppFixture>
{
    private readonly PostgresFixture fixture = host.Db;
    private readonly AppFactory app = host.App;

    private static Dictionary<string, string> Fields(int exerciseId, string kg, string amount, string? rpe = null)
    {
        var fields = new Dictionary<string, string>
        {
            ["clientId"] = Guid.NewGuid().ToString(), ["sessionExerciseId"] = exerciseId.ToString(), ["weightKg"] = kg, ["reps"] = amount, ["isWarmup"] = "false",
        };
        if (rpe is not null) fields["rpe"] = rpe;
        return fields;
    }

    private static async Task<SessionExercise> StartWithAsync(UserScope s, int exerciseId)
    {
        var session = await s.Sessions.StartAsync(null, default);
        return await s.Sessions.GetExerciseAsync(await s.Sessions.AddExerciseAsync(session.Id, exerciseId, default), default);
    }

    private static async Task<int> IdAsync(UserScope s, string name) => await s.Db.Exercises.Where(e => e.Name == name).Select(e => e.Id).SingleAsync();

    [Fact]
    public async Task A_plank_is_logged_changed_and_suggested_in_seconds()
    {
        var (client, userId) = await app.SignedInUserAsync();
        await using var s = new UserScope(fixture, userId);
        var plank = await IdAsync(s, "Plank");
        var slot = await StartWithAsync(s, plank);
        slot.IsTimed.Should().BeTrue();
        var token = await AppFactory.TokenAsync(client, $"/train/sessions/{slot.SessionId}");

        var row = await (await AppFactory.PostAsync(client, "/train/sets", token, Fields(slot.Id, "0", "300"))).Content.ReadAsStringAsync();
        row.Should().Contain("aria-label=\"Seconds\"").And.Contain("value=\"300\"");
        s.Db.ChangeTracker.Clear();
        var set = await s.Db.Sets.SingleAsync();
        (set.Reps, set.Seconds).Should().Be((0, 300));

        (await AppFactory.PostAsync(client, $"/train/sets/{set.Id}/update", token, new() { ["weightKg"] = "0", ["reps"] = "45" })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        s.Db.ChangeTracker.Clear();
        set = await s.Db.Sets.SingleAsync();
        (set.Reps, set.Seconds).Should().Be((0, 45));
        (await AppFactory.PostAsync(client, "/train/sets", token, Fields(slot.Id, "0", "0"))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await client.GetStringAsync($"/progress?exercise={plank}")).Should().NotContain("1 to 12 reps");

        await s.Sessions.FinishAsync(slot.SessionId, default);
        WebUtility.HtmlDecode(await client.GetStringAsync($"/train/sessions/{slot.SessionId}/summary")).Should().Contain("45\u00a0s").And.NotContain("0\u00a0×\u00a00");
        var next = await StartWithAsync(s, plank);
        var page = WebUtility.HtmlDecode(await client.GetStringAsync($"/train/sessions/{next.SessionId}"));
        page.Should().Contain("Hold each set 5 s longer").And.Contain("data-suggested=\"50\"").And.Contain("Last time: 45\u00a0s").And.NotContain("8–12 reps");
        (await client.GetStringAsync($"/train/exercises/{plank}/settings")).Should().Contain("ex-note").And.NotContain("ex-increment");
    }

    [Fact]
    public async Task An_exercise_switched_back_to_time_goes_on_from_its_last_timed_session()
    {
        var (client, userId) = await app.SignedInUserAsync();
        await using var s = new UserScope(fixture, userId);
        var plank = await IdAsync(s, "Plank");
        bool[] kinds = [true, false, false];
        foreach (var timed in kinds)
        {
            var slot = await StartWithAsync(s, plank);
            slot.IsTimed = timed;
            await s.Db.SaveChangesAsync();
            await s.Sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), slot.Id, 0, 40, null, false, null), default);
            await s.Sessions.FinishAsync(slot.SessionId, default);
        }

        var next = await StartWithAsync(s, plank);
        var page = WebUtility.HtmlDecode(await client.GetStringAsync($"/train/sessions/{next.SessionId}"));
        page.Should().Contain("data-suggested=\"45\"").And.Contain("Hold each set 5 s longer").And.Contain("Last time: 0\u00a0×\u00a040");
    }

    [Fact]
    public async Task A_plank_logged_as_repetitions_before_keeps_them()
    {
        var (client, userId) = await app.SignedInUserAsync();
        await using var s = new UserScope(fixture, userId);
        var plank = await IdAsync(s, "Plank");
        var old = await StartWithAsync(s, plank);
        old.IsTimed = false; // as every workout from before timed sets
        await s.Db.SaveChangesAsync();
        var token = await AppFactory.TokenAsync(client, $"/train/sessions/{old.SessionId}");

        // Also one still waiting on the phone when the new version arrived.
        (await AppFactory.PostAsync(client, "/train/sets", token, Fields(old.Id, "0", "45"))).StatusCode.Should().Be(HttpStatusCode.OK);
        s.Db.ChangeTracker.Clear();
        var set = await s.Db.Sets.SingleAsync();
        (set.Reps, set.Seconds).Should().Be((45, null));
        await s.Sessions.FinishAsync(old.SessionId, default);
        (await client.GetStringAsync($"/train/sessions/{old.SessionId}")).Should().Contain("aria-label=\"Reps\"").And.NotContain("aria-label=\"Seconds\"");

        var next = await StartWithAsync(s, plank);
        var page = WebUtility.HtmlDecode(await client.GetStringAsync($"/train/sessions/{next.SessionId}"));
        page.Should().Contain("Last time: 0\u00a0×\u00a045").And.Contain("aria-label=\"Seconds\"").And.NotContain("s longer");
    }

    [Fact]
    public async Task An_own_exercise_can_be_timed_and_a_started_workout_keeps_its_way_of_counting()
    {
        var (client, userId) = await app.SignedInUserAsync();
        await using var s = new UserScope(fixture, userId);
        var token = await AppFactory.TokenAsync(client, "/settings/exercises/new");
        (await AppFactory.PostAsync(client, "/settings/exercises", token, new()
        {
            ["name"] = "Wall sit", ["primaryMuscle"] = "Quads", ["equipment"] = "Bodyweight", ["timed"] = "true",
        })).StatusCode.Should().Be(HttpStatusCode.Redirect);
        var mine = await s.Db.Exercises.SingleAsync(e => e.OwnerUserId == userId);
        mine.IsTimed.Should().BeTrue();
        (await client.GetStringAsync($"/settings/exercises/{mine.Id}")).Should().MatchRegex("name=\"timed\"[^>]*checked");

        var slot = await StartWithAsync(s, mine.Id);
        await s.Exercises.UpdateAsync(mine.Id, mine.Name, mine.PrimaryMuscle, mine.Equipment, [], false, default);
        (await s.Sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), slot.Id, 0, 60, null, false, null), default)).Seconds.Should().Be(60);

        var bench = await IdAsync(s, "Bench press");
        var (_, swapped) = await s.Sessions.SwapExerciseAsync(slot.Id, bench, default);
        (await s.Sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), swapped, 60, 8, null, false, null), default)).Reps.Should().Be(8);
        var side = await IdAsync(s, "Side plank");
        var (_, timed) = await s.Sessions.SwapExerciseAsync(await s.Sessions.AddExerciseAsync(slot.SessionId, bench, default), side, default);
        (await s.Sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), timed, 0, 30, null, false, null), default)).Seconds.Should().Be(30);
    }

    [Fact]
    public async Task Invalid_right_reps_do_not_turn_into_equal_sides()
    {
        var (client, id) = await app.SignedInUserAsync();
        await using var s = new UserScope(fixture, id);
        var slot = await StartWithAsync(s, await IdAsync(s, "Bulgarian split squat"));
        var token = await AppFactory.TokenAsync(client, $"/train/sessions/{slot.SessionId}");
        var stored = await s.Sessions.LogSetAsync(new(Guid.NewGuid(), slot.Id, 12, 10, null, false, null, 8), default);
        var fields = Fields(slot.Id, "12", "10");
        fields["repsRight"] = "8.5";
        (await AppFactory.PostAsync(client, $"/train/sets/{stored.Id}/update", token, fields)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await s.Db.Sets.AsNoTracking().SingleAsync()).RepsRight.Should().Be(8);
        (await AppFactory.PostAsync(client, "/train/sets", token, fields)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var batch = fields.ToDictionary(f => $"sets[0].{f.Key}", f => f.Value);
        foreach (var pair in Fields(slot.Id, "12", "9")) batch[$"sets[1].{pair.Key}"] = pair.Value;
        var response = await AppFactory.PostAsync(client, "/train/sets/batch", token, batch);
        (await response.Content.ReadAsStringAsync()).Should().Contain("data-status=\"400\"").And.Contain("data-status=\"200\"");
        (await s.Db.Sets.CountAsync()).Should().Be(2);
    }

    [Fact]
    public async Task Rpe_shows_once_turned_on_and_a_later_edit_keeps_it()
    {
        var (client, userId) = await app.SignedInUserAsync();
        await using var s = new UserScope(fixture, userId);
        var slot = await StartWithAsync(s, await IdAsync(s, "Bench press"));
        var page = $"/train/sessions/{slot.SessionId}";
        var token = await AppFactory.TokenAsync(client, page);
        (await client.GetStringAsync(page)).Should().NotContain("has-rpe");

        (await AppFactory.PostAsync(client, "/settings/training", token, new()
        {
            ["autosave"] = "true", ["trackRpe"] = "true", ["defaultWeightIncrementKg"] = "2.5", ["defaultWorkingSets"] = "3", ["defaultRestSeconds"] = "120", ["barWeightKg"] = "20",
        })).IsSuccessStatusCode.Should().BeTrue();
        (await client.GetStringAsync(page)).Should().Contain("has-rpe");
        (await client.GetStringAsync("/settings/training")).Should().MatchRegex("name=\"trackRpe\"[^>]*checked");

        var batch = Fields(slot.Id, "80", "8", "8.5").ToDictionary(f => $"sets[0].{f.Key}", f => f.Value);
        var row = await (await AppFactory.PostAsync(client, "/train/sets/batch", token, batch)).Content.ReadAsStringAsync();
        row.Should().MatchRegex("value=\"8.5\" selected");
        (await AppFactory.PostAsync(client, "/train/sets", token, Fields(slot.Id, "80", "8", "4"))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        s.Db.ChangeTracker.Clear();
        (await s.Db.Sets.SingleAsync()).Rpe.Should().Be(8.5m);

        // Turned off again, a finished workout still shows what was rated.
        await s.Sessions.FinishAsync(slot.SessionId, default);
        await s.Db.Profiles.ExecuteUpdateAsync(p => p.SetProperty(x => x.HiddenFeatures, x => x.HiddenFeatures | Plate.Core.Domain.HiddenFeatures.RateSets));
        (await client.GetStringAsync(page)).Should().Contain("has-rpe");
        var added = await AppFactory.PostAsync(client, $"/train/session-exercises/{slot.Id}/slots", token);
        (await added.Content.ReadAsStringAsync()).Should().Contain("name=\"rpe\"");
        var rated = await s.Db.Sets.SingleAsync();
        await AppFactory.PostAsync(client, $"/train/sets/{rated.Id}/delete", token);
        var another = await AppFactory.PostAsync(client, $"/train/session-exercises/{slot.Id}/slots", token);
        (await another.Content.ReadAsStringAsync()).Should().Contain("name=\"rpe\"");
    }

    [Fact]
    public void A_set_reads_in_one_line()
    {
        Format.Set(new LoggedSet(80, 8, Rpe: 8.5m), EffortScale.Rpe).Should().Be("80 × 8 @8.5");
        Format.Set(new LoggedSet(80, 8, Rpe: 8.5m), EffortScale.Rir).Should().Be("80 × 8 (1.5 left)");
        Format.Set(new LoggedSet(80, 8), EffortScale.Rir).Should().Be("80 × 8");
        Format.Set(new LoggedSet(80, 8, Rpe: 8.5m)).Should().Be("80 × 8");
        Format.Set(new LoggedSet(0, 0, Seconds: 45)).Should().Be("45 s");
        Format.Set(new LoggedSet(10, 0, Seconds: 45)).Should().Be("10 × 45 s");
    }

    [Fact]
    public async Task The_library_marks_its_holds()
    {
        await using var db = fixture.CreateContext(null);
        (await db.Exercises.Where(e => e.OwnerUserId == null && e.IsTimed).Select(e => e.Name).ToListAsync()).Should().BeEquivalentTo("Plank", "Side plank");
    }
}
