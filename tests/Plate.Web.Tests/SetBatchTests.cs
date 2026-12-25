using System.Net;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Plate.Web.Features.Training;

namespace Plate.Web.Tests;

/// <summary>Batched offline set sync (<c>POST /train/sets/batch</c>): order, idempotency, per-row errors, isolation and limits.</summary>
public class SetBatchTests(AppFixture host) : IClassFixture<AppFixture>
{
    private readonly PostgresFixture fixture = host.Db;
    private readonly AppFactory app = host.App;

    private async Task<(HttpClient Client, string UserId, int SessionId, int Exercise1Id, int Exercise2Id, string Token)> ActiveSessionAsync()
    {
        var (client, userId) = await app.SignedInUserAsync();
        await using var s = new UserScope(fixture, userId);
        var bench = await s.Db.Exercises.FirstAsync(e => e.Name == "Bench press");
        var row = await s.Db.Exercises.FirstAsync(e => e.Name == "Barbell row");
        var template = await s.Templates.CreateAsync("Upper", default);
        await s.Templates.AddExercisesAsync(template.Id, [bench.Id, row.Id], default);
        var session = await s.Sessions.GetAsync((await s.Sessions.StartAsync(template.Id, default)).Id, default);
        var token = await AppFactory.TokenAsync(client, $"/train/sessions/{session.Id}");
        return (client, userId, session.Id, session.Exercises[0].Id, session.Exercises[1].Id, token);
    }

    private static Dictionary<string, string> BatchFields(params (Guid ClientId, int ExerciseId, string Weight, string Reps, bool Warmup, DateTimeOffset? CompletedAt)[] items)
    {
        var fields = new Dictionary<string, string>();
        for (var i = 0; i < items.Length; i++)
        {
            var item = items[i];
            fields[$"sets[{i}].clientId"] = item.ClientId.ToString();
            fields[$"sets[{i}].sessionExerciseId"] = item.ExerciseId.ToString();
            fields[$"sets[{i}].weightKg"] = item.Weight;
            fields[$"sets[{i}].reps"] = item.Reps;
            fields[$"sets[{i}].isWarmup"] = item.Warmup ? "true" : "false";
            if (item.CompletedAt is { } at)
            {
                fields[$"sets[{i}].completedAt"] = at.ToString("O");
            }
        }
        return fields;
    }

    private static List<(string ClientId, int Status, string? Error, string InnerHtml)> ParseRows(string html) =>
        Regex.Matches(html, """<div data-batch="([^"]*)" data-status="(\d+)"(?: data-error="([^"]*)")?>([\s\S]*?)</div>""")
            .Select(m => (
                m.Groups[1].Value,
                int.Parse(m.Groups[2].Value),
                m.Groups[3].Success ? WebUtility.HtmlDecode(m.Groups[3].Value) : null,
                m.Groups[4].Value))
            .ToList();

    [Fact]
    public async Task Logs_multiple_sets_in_order_and_returns_a_row_for_each()
    {
        var (client, userId, _, ex1, ex2, token) = await ActiveSessionAsync();
        var c1 = Guid.NewGuid();
        var c2 = Guid.NewGuid();
        var c3 = Guid.NewGuid();

        var response = await AppFactory.PostAsync(client, "/train/sets/batch", token, BatchFields(
            (c1, ex1, "40", "10", true, DateTimeOffset.UtcNow),
            (c2, ex1, "80", "8", false, DateTimeOffset.UtcNow),
            (c3, ex2, "65.5", "10", false, DateTimeOffset.UtcNow)));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var rows = ParseRows(await response.Content.ReadAsStringAsync());
        rows.Should().HaveCount(3);
        rows.Select(r => (r.ClientId, r.Status)).Should().Equal(
            (c1.ToString(), 200), (c2.ToString(), 200), (c3.ToString(), 200));
        rows.Should().OnlyContain(r => r.InnerHtml.Contains("set-row done"));

        await using var db = fixture.CreateContext(userId);
        var saved = await db.Sets.Where(x => x.SessionExerciseId == ex1 || x.SessionExerciseId == ex2).OrderBy(x => x.Id).ToListAsync();
        saved.Select(s => (s.ClientId, s.WeightKg, s.Reps, s.IsWarmup, s.SetNumber)).Should().Equal(
            (c1, 40m, 10, true, 1),
            (c2, 80m, 8, false, 1),
            (c3, 65.5m, 10, false, 1));
    }

    [Fact]
    public async Task Replaying_duplicate_client_ids_is_idempotent_and_deleted_sets_return_blank_rows()
    {
        var (client, userId, _, ex1, _, token) = await ActiveSessionAsync();
        var c1 = Guid.NewGuid();
        var c2 = Guid.NewGuid();
        var fields = BatchFields(
            (c1, ex1, "80", "8", false, null),
            (c1, ex1, "80", "8", false, null),
            (c2, ex1, "82.5", "6", false, null));

        var first = await AppFactory.PostAsync(client, "/train/sets/batch", token, fields);
        var second = await AppFactory.PostAsync(client, "/train/sets/batch", token, fields);

        first.StatusCode.Should().Be(HttpStatusCode.OK);
        second.StatusCode.Should().Be(HttpStatusCode.OK);
        ParseRows(await second.Content.ReadAsStringAsync()).Select(r => r.Status).Should().Equal(200, 200, 200);

        await using var s = new UserScope(fixture, userId);
        var sets = await s.Db.Sets.Where(x => x.SessionExerciseId == ex1).OrderBy(x => x.SetNumber).ToListAsync();
        sets.Select(x => x.ClientId).Should().Equal(c1, c2);

        // Soft-delete c2 and replay it inside a batch: must return a blank row (not re-create or show done).
        await s.Sessions.DeleteSetAsync(sets[1].Id, default);
        var replay = await AppFactory.PostAsync(client, "/train/sets/batch", token, BatchFields(
            (c1, ex1, "80", "8", false, null),
            (c2, ex1, "82.5", "6", false, null)));
        var replayRows = ParseRows(await replay.Content.ReadAsStringAsync());
        replayRows[0].InnerHtml.Should().Contain("set-row done");
        replayRows[1].ClientId.Should().Be(c2.ToString());
        replayRows[1].Status.Should().Be(200);
        replayRows[1].InnerHtml.Should().Contain("data-log-set").And.NotContain("set-row done");
    }

    // An unanswered batch is sent again beside the first, so two copies can be saving at the same moment.
    [Fact]
    public async Task Copies_of_a_batch_sent_at_the_same_time_save_each_set_once()
    {
        var (client, userId, _, ex1, ex2, token) = await ActiveSessionAsync();
        var ids = Enumerable.Range(0, 12).Select(_ => Guid.NewGuid()).ToArray();
        var fields = BatchFields([.. ids.Select((id, i) => (id, i % 2 == 0 ? ex1 : ex2, "80", "8", false, (DateTimeOffset?)null))]);

        var answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => AppFactory.PostAsync(client, "/train/sets/batch", token, fields)));

        foreach (var answer in answers)
        {
            answer.StatusCode.Should().Be(HttpStatusCode.OK);
            var rows = ParseRows(await answer.Content.ReadAsStringAsync());
            rows.Select(r => r.ClientId).Should().Equal(ids.Select(id => id.ToString()));
            rows.Should().OnlyContain(r => r.Status == 200 && r.InnerHtml.Contains("set-row done"));
        }

        await using var db = fixture.CreateContext(userId);
        foreach (var exercise in new[] { ex1, ex2 })
        {
            var saved = await db.Sets.Where(x => x.SessionExerciseId == exercise).OrderBy(x => x.SetNumber).ToListAsync();
            saved.Select(x => x.SetNumber).Should().Equal(1, 2, 3, 4, 5, 6);
            saved.Select(x => x.ClientId).Should().Equal(ids.Where((_, i) => i % 2 == (exercise == ex1 ? 0 : 1)));
        }
    }

    [Fact]
    public async Task Mixed_valid_invalid_and_missing_sets_are_settled_independently()
    {
        var (client, userId, _, ex1, _, token) = await ActiveSessionAsync();
        var ok1 = Guid.NewGuid();
        var bad = Guid.NewGuid();
        var missing = Guid.NewGuid();
        var ok2 = Guid.NewGuid();

        var response = await AppFactory.PostAsync(client, "/train/sets/batch", token, BatchFields(
            (ok1, ex1, "70", "10", false, null),
            (bad, ex1, "-5", "10", false, null),
            (missing, 999_999, "70", "10", false, null),
            (ok2, ex1, "75", "8", false, null)));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var rows = ParseRows(await response.Content.ReadAsStringAsync());
        rows.Select(r => (r.ClientId, r.Status)).Should().Equal(
            (ok1.ToString(), 200),
            (bad.ToString(), 400),
            (missing.ToString(), 404),
            (ok2.ToString(), 200));
        rows[0].InnerHtml.Should().Contain("set-row done");
        rows[1].Error.Should().Contain("Weight must be between 0 and 9999.99 kg.");
        rows[1].InnerHtml.Should().BeEmpty();
        rows[2].Error.Should().BeNull();
        rows[2].InnerHtml.Should().BeEmpty();
        rows[3].InnerHtml.Should().Contain("set-row done");

        await using var db = fixture.CreateContext(userId);
        var saved = await db.Sets.Where(x => x.SessionExerciseId == ex1).OrderBy(x => x.SetNumber).ToListAsync();
        saved.Select(x => (x.ClientId, x.WeightKg, x.Reps)).Should().Equal((ok1, 70m, 10), (ok2, 75m, 8));
    }

    [Fact]
    public async Task Rejects_another_users_exercise_and_client_id_without_affecting_own_sets()
    {
        var (clientA, userA, _, exA, _, tokenA) = await ActiveSessionAsync();
        var (_, userB, _, exB, _, _) = await ActiveSessionAsync();
        var clientIdB = Guid.NewGuid();
        await using (var asB = new UserScope(fixture, userB))
        {
            await asB.Sessions.LogSetAsync(new LogSetInput(clientIdB, exB, 120, 5, null, false, null), default);
        }

        var ownId = Guid.NewGuid();
        var attackExId = Guid.NewGuid();
        var response = await AppFactory.PostAsync(clientA, "/train/sets/batch", tokenA, BatchFields(
            (ownId, exA, "60", "10", false, null),
            (attackExId, exB, "10", "1", false, null),
            (clientIdB, exA, "10", "1", false, null)));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var rows = ParseRows(await response.Content.ReadAsStringAsync());
        rows.Select(r => (r.ClientId, r.Status)).Should().Equal(
            (ownId.ToString(), 200),
            (attackExId.ToString(), 404),
            (clientIdB.ToString(), 404));
        rows[1].InnerHtml.Should().BeEmpty();
        rows[2].InnerHtml.Should().BeEmpty();

        await using var check = fixture.CreateContext(null);
        (await check.Sets.IgnoreQueryFilters().CountAsync(x => x.SessionExerciseId == exB)).Should().Be(1);
        (await check.Sets.IgnoreQueryFilters().CountAsync(x => x.SessionExerciseId == exA)).Should().Be(1);
    }

    [Fact]
    public async Task Rejects_empty_and_over_50_batches_and_accepts_50()
    {
        var (client, userId, _, ex1, _, token) = await ActiveSessionAsync();

        (await AppFactory.PostAsync(client, "/train/sets/batch", token, new())).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var fiftyOne = Enumerable.Range(0, 51).Select(_ => (Guid.NewGuid(), ex1, "50", "5", false, (DateTimeOffset?)null)).ToArray();
        (await AppFactory.PostAsync(client, "/train/sets/batch", token, BatchFields(fiftyOne))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        await using (var db = fixture.CreateContext(userId))
        {
            (await db.Sets.CountAsync(x => x.SessionExerciseId == ex1)).Should().Be(0);
        }

        var fifty = Enumerable.Range(0, 50).Select(_ => (Guid.NewGuid(), ex1, "50", "5", false, (DateTimeOffset?)null)).ToArray();
        var ok = await AppFactory.PostAsync(client, "/train/sets/batch", token, BatchFields(fifty));
        ok.StatusCode.Should().Be(HttpStatusCode.OK);
        ParseRows(await ok.Content.ReadAsStringAsync()).Should().HaveCount(50).And.OnlyContain(r => r.Status == 200);
        await using (var db = fixture.CreateContext(userId))
        {
            (await db.Sets.CountAsync(x => x.SessionExerciseId == ex1)).Should().Be(50);
        }
    }

    [Fact]
    public async Task Requires_antiforgery_token_and_matching_queue_owner()
    {
        var (clientA, userA, _, exA, _, tokenA) = await ActiveSessionAsync();
        var (clientB, _, _, _, _, _) = await ActiveSessionAsync();
        var ownerA = await AppFactory.QueueOwnerAsync(clientA);
        var fields = BatchFields((Guid.NewGuid(), exA, "60", "10", false, null));

        // Missing antiforgery token -> 400.
        using (var noToken = new HttpRequestMessage(HttpMethod.Post, "/train/sets/batch") { Content = new FormUrlEncodedContent(fields) })
        {
            noToken.Headers.Add("HX-Request", "true");
            (await clientA.SendAsync(noToken)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }

        // Account mismatch on queue header -> 409 before antiforgery/action runs.
        using (var mismatch = new HttpRequestMessage(HttpMethod.Post, "/train/sets/batch") { Content = new FormUrlEncodedContent(fields) })
        {
            mismatch.Headers.Add("HX-Request", "true");
            mismatch.Headers.Add("X-Gym-Queue", "1");
            mismatch.Headers.Add("X-Gym-User", ownerA);
            mismatch.Headers.Add("RequestVerificationToken", tokenA);
            var response = await clientB.SendAsync(mismatch);
            response.StatusCode.Should().Be(HttpStatusCode.Conflict);
            response.Headers.Should().ContainKey("X-Gym-Account-Mismatch");
        }

        // Unauthenticated HX-Request -> 401.
        using (var anon = new HttpRequestMessage(HttpMethod.Post, "/train/sets/batch") { Content = new FormUrlEncodedContent(fields) })
        {
            anon.Headers.Add("HX-Request", "true");
            (await app.NewClient().SendAsync(anon)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }

        await using var db = fixture.CreateContext(userA);
        (await db.Sets.CountAsync(x => x.SessionExerciseId == exA)).Should().Be(0);
    }
}
