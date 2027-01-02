using System.Net;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Plate.Core.Domain;
using Plate.Web.Features.Training;

namespace Plate.Web.Tests;

/// <summary>The warm-up sets one tap adds (SPEC 5.16).</summary>
public class WarmupRampTests(AppFixture host) : IClassFixture<AppFixture>
{
    /// <summary>The kg × reps the exercise's empty warm-up rows suggest, "" for a row with nothing suggested.</summary>
    private static IEnumerable<string> Warmups(string html) =>
        Regex.Matches(html, "<form class=\"set-row warmup\".*?</form>", RegexOptions.Singleline)
            .Select(m => Regex.Matches(m.Value, "data-suggested=\"([^\"]*)\"").Select(x => x.Groups[1].Value).ToList())
            .Select(x => string.Join(" × ", x).Trim(' ', '×'));

    /// <summary>A workout of squats running after one at 97.5 kg that reached the top of the range, so 100 kg is suggested.</summary>
    private static async Task<(int Session, int Slot)> SquatsAsync(UserScope s)
    {
        var squat = await s.Db.Exercises.Where(e => e.Name == "Squat" && e.OwnerUserId == null).Select(e => e.Id).SingleAsync();
        var started = DateTimeOffset.UtcNow.AddDays(-3);
        s.Db.Sessions.Add(new WorkoutSession
        {
            UserId = s.UserId, StartedAt = started, EndedAt = started.AddHours(1),
            Exercises =
            [
                new SessionExercise
                {
                    ExerciseId = squat, RepMin = 8, RepMax = 12, WorkingSets = 3, WeightIncrementKg = 2.5m, RestSeconds = 90,
                    Sets = [.. Enumerable.Range(1, 3).Select(i => new SetEntry { ClientId = Guid.NewGuid(), SetNumber = i, CompletedAt = started.AddMinutes(i), WeightKg = 97.5m, Reps = 12 })],
                },
            ],
        });
        await s.Db.SaveChangesAsync();
        var session = await s.Sessions.StartAsync(null, default);
        return (session.Id, await s.Sessions.AddExerciseAsync(session.Id, squat, default));
    }

    [Fact]
    public async Task One_tap_adds_the_ramp_and_a_reload_leaves_out_what_was_removed_or_logged()
    {
        var (client, id) = await host.App.SignedInUserAsync();
        await using var s = new UserScope(host.Db, id);
        var (session, slot) = await SquatsAsync(s);
        var page = $"/train/sessions/{session}";
        var token = await AppFactory.TokenAsync(client, page);
        async Task<string> AddAsync() => await (await AppFactory.PostAsync(client, $"/train/session-exercises/{slot}/slots?warmup=true", token)).Content.ReadAsStringAsync();

        var added = await AddAsync();
        Warmups(added).Should().Equal("20 × 10", "40 × 5", "60 × 3", "80 × 2");
        Warmups(await client.GetStringAsync(page)).Should().Equal("20 × 10", "40 × 5", "60 × 3", "80 × 2");

        // The empty bar swiped away, then 60 kg logged as 62.5.
        var remove = WebUtility.HtmlDecode(Regex.Match(added, "hx-post=\"([^\"]*slots/remove[^\"]*)\"").Groups[1].Value);
        (await AppFactory.PostAsync(client, remove, token)).IsSuccessStatusCode.Should().BeTrue();
        Warmups(await client.GetStringAsync(page)).Should().Equal("40 × 5", "60 × 3", "80 × 2");
        s.Db.ChangeTracker.Clear();
        await s.Sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), slot, 62.5m, 3, null, true, null), default);
        Warmups(await client.GetStringAsync(page)).Should().Equal("40 × 5", "80 × 2");

        Warmups(await AddAsync()).Should().Equal([""], "the ramp is there, so this is one more row");
        Warmups(await client.GetStringAsync(page)).Should().Equal("40 × 5", "80 × 2", "");
    }

    [Fact]
    public async Task Without_a_working_weight_or_with_the_switch_off_it_adds_one_empty_row()
    {
        var (client, id) = await host.App.SignedInUserAsync();
        await using var s = new UserScope(host.Db, id);
        var (session, slot) = await SquatsAsync(s);
        var bench = await s.Db.Exercises.Where(e => e.Name == "Bench press" && e.OwnerUserId == null).Select(e => e.Id).SingleAsync();
        var first = await s.Sessions.AddExerciseAsync(session, bench, default);
        var token = await AppFactory.TokenAsync(client, "/settings/features");

        Warmups(await (await AppFactory.PostAsync(client, $"/train/session-exercises/{first}/slots?warmup=true", token)).Content.ReadAsStringAsync()).Should().Equal("");
        await AppFactory.PostAsync(client, "/settings/features", token, new() { ["feature"] = "WarmupRamp", ["enabled"] = "false", ["autosave"] = "true" });
        Warmups(await (await AppFactory.PostAsync(client, $"/train/session-exercises/{slot}/slots?warmup=true", token)).Content.ReadAsStringAsync()).Should().Equal("");
        (await client.GetStringAsync($"/train/session-exercises/{slot}/plates?weight=100")).Should().NotContain("plates-ramp");
    }

    [Fact]
    public async Task The_plates_sheet_lists_the_ramp_for_the_weight_in_it()
    {
        var (client, id) = await host.App.SignedInUserAsync();
        await using var s = new UserScope(host.Db, id);
        var (_, slot) = await SquatsAsync(s);
        async Task<IEnumerable<string>> RampAsync(string weight) =>
            Regex.Matches(await client.GetStringAsync($"/train/session-exercises/{slot}/plates?weight={weight}&typed=true"), "plates-ramp num\"><span>([^<]*)</span><span class=\"row-sub\">([^<]*)<")
                .Select(m => WebUtility.HtmlDecode($"{m.Groups[1].Value}: {m.Groups[2].Value}"));

        (await RampAsync("140")).Should().Equal("20 × 10: Just the bar", "55 × 5: 15 + 2.5", "82.5 × 3: 25 + 5 + 1.25", "110 × 2: 25 + 20");
        (await RampAsync("15")).Should().BeEmpty();
        (await RampAsync("")).Should().BeEmpty();
    }

    [Fact]
    public async Task Another_accounts_exercise_gets_no_rows()
    {
        var (_, id) = await host.App.SignedInUserAsync();
        var (stranger, _) = await host.App.SignedInUserAsync();
        await using var s = new UserScope(host.Db, id);
        var (_, slot) = await SquatsAsync(s);
        var token = await AppFactory.TokenAsync(stranger, "/settings/features");

        (await AppFactory.PostAsync(stranger, $"/train/session-exercises/{slot}/slots?warmup=true", token)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await s.Db.SessionExercises.AsNoTracking().SingleAsync(e => e.Id == slot)).WarmupSlots.Should().Be(0);
    }
}
