using System.Net;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Plate.Core.Domain;

namespace Plate.Web.Tests;

/// <summary>The exercise's history, opened over a running workout (SPEC 7).</summary>
public class ExerciseHistoryPageTests(AppFixture host) : IClassFixture<AppFixture>
{
    private static async Task<string> TextAsync(HttpClient client, string path) => WebUtility.HtmlDecode(await client.GetStringAsync(path)).Replace('\u00a0', ' ');

    private static IEnumerable<string> Sessions(string html) =>
        Regex.Matches(html, "row-sub\">[^<]*</span>\\s*<span class=\"num\">([^<]*)</span>").Select(m => m.Groups[1].Value);

    /// <summary>A workout of one exercise, days ago, finished unless told otherwise.</summary>
    private static async Task WorkoutAsync(UserScope s, int exerciseId, int daysAgo, bool finished, params SetEntry[] sets)
    {
        var started = DateTimeOffset.UtcNow.AddDays(-daysAgo).AddMinutes(-90);
        for (var i = 0; i < sets.Length; i++) (sets[i].ClientId, sets[i].SetNumber, sets[i].CompletedAt) = (Guid.NewGuid(), i + 1, started.AddMinutes(i));
        s.Db.Sessions.Add(new WorkoutSession
        {
            UserId = s.UserId, StartedAt = started, EndedAt = finished ? started.AddHours(1) : null,
            Exercises = [new SessionExercise { ExerciseId = exerciseId, RepMin = 5, RepMax = 8, WorkingSets = sets.Length, WeightIncrementKg = 2.5m, RestSeconds = 90, Sets = [.. sets] }],
        });
        await s.Db.SaveChangesAsync();
    }

    [Fact]
    public async Task It_lists_only_the_accounts_own_finished_workouts_newest_first()
    {
        var (client, id) = await host.App.SignedInUserAsync();
        var (_, strangerId) = await host.App.SignedInUserAsync();
        await using var s = new UserScope(host.Db, id);
        await using var stranger = new UserScope(host.Db, strangerId);
        var bench = await s.Db.Exercises.Where(e => e.Name == "Bench press" && e.OwnerUserId == null).Select(e => e.Id).SingleAsync();
        await WorkoutAsync(stranger, bench, 1, true, new SetEntry { WeightKg = 222, Reps = 5 });
        await WorkoutAsync(s, bench, 9, true, new SetEntry { WeightKg = 80, Reps = 8 }, new SetEntry { WeightKg = 82.5m, Reps = 6, Rpe = 8 });
        await WorkoutAsync(s, bench, 2, true, new SetEntry { WeightKg = 40, Reps = 10, IsWarmup = true }, new SetEntry { WeightKg = 75, Reps = 12 });
        await WorkoutAsync(s, bench, 0, false, new SetEntry { WeightKg = 111, Reps = 1 });

        var html = await TextAsync(client, $"/train/exercises/{bench}/history");

        Sessions(html).Should().Equal("75 × 12", "80 × 8 · 82.5 × 6");
        html.Should().Contain("105<span class=\"metric-unit\">kg</span>").And.Contain("<b>82.5</b>").And.Contain("class=\"spark\"");
        html.Should().NotContain("222").And.NotContain("111");

        await s.Db.Profiles.ExecuteUpdateAsync(p => p.SetProperty(x => x.HiddenFeatures, HiddenFeatures.None));
        Sessions(await TextAsync(client, $"/train/exercises/{bench}/history")).Last().Should().Be("80 × 8 · 82.5 × 6 @8", "ratings show while rating is on");
    }

    [Fact]
    public async Task A_timed_exercise_shows_its_longest_hold_and_one_never_done_says_so()
    {
        var (client, id) = await host.App.SignedInUserAsync();
        await using var s = new UserScope(host.Db, id);
        var plank = await s.Db.Exercises.Where(e => e.Name == "Plank" && e.OwnerUserId == null).Select(e => e.Id).SingleAsync();
        (await TextAsync(client, $"/train/exercises/{plank}/history")).Should().Contain("No finished workouts with this exercise yet.").And.NotContain("Longest hold");
        await WorkoutAsync(s, plank, 3, true, new SetEntry { Seconds = 45 }, new SetEntry { Seconds = 70 });

        var html = await TextAsync(client, $"/train/exercises/{plank}/history");

        html.Should().Contain("Longest hold").And.Contain("70<span class=\"metric-unit\">s</span>").And.NotContain("Estimated 1RM").And.NotContain("Heaviest weight");
        Sessions(html).Should().Equal("45 s · 70 s");
    }

    [Fact]
    public async Task Another_accounts_own_exercise_is_not_found()
    {
        var (client, _) = await host.App.SignedInUserAsync();
        var (_, strangerId) = await host.App.SignedInUserAsync();
        await using var stranger = new UserScope(host.Db, strangerId);
        var own = await stranger.Exercises.CreateAsync("Secret press", Muscle.Chest, Equipment.Barbell, [], false, default);

        (await client.GetAsync($"/train/exercises/{own.Id}/history")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
