using System.Net;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Plate.Core.Domain;
using Plate.Web.Features.Analytics;

namespace Plate.Web.Tests;

/// <summary>What a set's rating is shown as and what it changes (SPEC 5.1, 5.2, 7).</summary>
public class EffortScaleTests(AppFixture host) : IClassFixture<AppFixture>
{
    private static async Task<string> TextAsync(HttpClient client, string path) => WebUtility.HtmlDecode(await client.GetStringAsync(path)).Replace('\u00a0', ' ');

    private static Task<int> BenchAsync(UserScope s) =>
        s.Db.Exercises.Where(e => e.Name == "Bench press" && e.OwnerUserId == null).Select(e => e.Id).SingleAsync();

    /// <summary>A finished workout of three sets of the exercise, some days ago.</summary>
    private static async Task<int> WorkoutAsync(UserScope s, int exerciseId, int daysAgo, decimal kg, int reps, decimal? rpe)
    {
        var started = DateTimeOffset.UtcNow.AddDays(-daysAgo).AddMinutes(-90);
        var session = new WorkoutSession
        {
            UserId = s.UserId, StartedAt = started, EndedAt = started.AddHours(1),
            Exercises =
            [
                new SessionExercise
                {
                    ExerciseId = exerciseId, RepMin = 8, RepMax = 12, WorkingSets = 3, WeightIncrementKg = 2.5m, RestSeconds = 90,
                    Sets = [.. Enumerable.Range(1, 3).Select(i => new SetEntry { ClientId = Guid.NewGuid(), SetNumber = i, CompletedAt = started.AddMinutes(i), WeightKg = kg, Reps = reps, Rpe = rpe })],
                },
            ],
        };
        s.Db.Sessions.Add(session);
        await s.Db.SaveChangesAsync();
        return session.Id;
    }

    [Fact]
    public async Task Choosing_reps_left_changes_what_a_rating_reads_as_and_not_what_is_stored()
    {
        var (client, id) = await host.App.SignedInUserAsync();
        await using var s = new UserScope(host.Db, id);
        var bench = await BenchAsync(s);
        await WorkoutAsync(s, bench, 2, 80, 9, 8.5m);
        var session = await s.Sessions.StartAsync(null, default);
        await s.Sessions.AddExerciseAsync(session.Id, bench, default);
        var page = $"/train/sessions/{session.Id}";
        var token = await AppFactory.TokenAsync(client, page);
        var form = new Dictionary<string, string>
        {
            ["autosave"] = "true", ["trackRpe"] = "true", ["defaultWeightIncrementKg"] = "2.5", ["defaultWorkingSets"] = "3", ["defaultRestSeconds"] = "120", ["barWeightKg"] = "20",
        };

        (await AppFactory.PostAsync(client, "/settings/training", token, form)).IsSuccessStatusCode.Should().BeTrue();
        var rpe = await TextAsync(client, page);
        rpe.Should().Contain("80 × 9 @8.5 ·").And.MatchRegex("value=\"8.5\"[^>]*>8.5</option>").And.Contain("<span class=\"set-rpe\">effort</span>");

        (await AppFactory.PostAsync(client, "/settings/training", token, new(form) { ["effortScale"] = "Rir" })).IsSuccessStatusCode.Should().BeTrue();
        var rir = await TextAsync(client, page);
        rir.Should().Contain("80 × 9 (1.5 left) ·").And.Contain("<span class=\"set-rpe\">left</span>");
        rir.Should().MatchRegex("value=\"10\"[^>]*>0</option>").And.MatchRegex("value=\"8.5\"[^>]*>1.5</option>").And.MatchRegex("value=\"5\"[^>]*>5</option>");
        (await s.Db.Sets.AsNoTracking().Select(x => x.Rpe).Distinct().ToListAsync()).Should().Equal(8.5m);

        // A page opened before the choice existed doesn't send it.
        await AppFactory.PostAsync(client, "/settings/training", token, form);
        (await client.GetStringAsync("/settings/training")).Should().MatchRegex("value=\"Rir\"[^>]*checked");
    }

    [Fact]
    public async Task Reps_to_spare_double_the_next_increase_and_count_in_the_estimate()
    {
        var (client, id) = await host.App.SignedInUserAsync();
        await using var s = new UserScope(host.Db, id);
        var bench = await BenchAsync(s);
        await WorkoutAsync(s, bench, 5, 80, 8, null);
        var easy = await WorkoutAsync(s, bench, 2, 80, 12, 7);
        var session = await s.Sessions.StartAsync(null, default);
        await s.Sessions.AddExerciseAsync(session.Id, bench, default);
        (await TextAsync(client, $"/train/sessions/{session.Id}")).Should().Contain("All sets hit").And.Contain("with reps to spare, +5 kg");

        var analytics = new TrainingAnalytics(s.Db, TimeProvider.System);
        // 12 reps with 3 left is past what the formula is good for, so it counts as 12; 8 with 3 left counts as 11.
        (await analytics.E1rmSeriesAsync(bench, default)).Select(p => p.E1rmKg).Should().Equal(101.3m, 112m);
        await s.Db.Sets.Where(x => x.SessionExercise.SessionId == easy).ExecuteUpdateAsync(x => x.SetProperty(e => e.Reps, 8));
        (await analytics.E1rmSeriesAsync(bench, default)).Select(p => p.E1rmKg).Should().Equal(101.3m, 109.3m);

        var html = await TextAsync(client, $"/train/exercises/{bench}/history");
        html.Should().Contain("From your best in the last 90 days: 109.3 kg");
        Regex.Matches(html, "ex-load num\"><span class=\"row-sub\">(\\d+%)</span><span>([^<]+)</span>")
            .Select(m => $"{m.Groups[1].Value} {m.Groups[2].Value}").Should()
            .HaveCount(8).And.StartWith("95% 105 × 1").And.Contain("80% 87.5 × 7");
    }

    [Fact]
    public async Task There_are_no_weights_by_reps_where_the_body_is_part_of_the_load()
    {
        var (client, id) = await host.App.SignedInUserAsync();
        await using var s = new UserScope(host.Db, id);
        var pullUp = await s.Db.Exercises.Where(e => e.Name == "Pull-up" && e.OwnerUserId == null).Select(e => e.Id).SingleAsync();
        await WorkoutAsync(s, pullUp, 2, 10, 6, null);

        (await TextAsync(client, $"/train/exercises/{pullUp}/history")).Should().Contain("Estimated 1RM").And.NotContain("ex-load");
    }
}
