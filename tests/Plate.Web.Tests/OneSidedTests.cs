using System.Net;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Plate.Core.Domain;
using Plate.Web.Features.Analytics;
using Plate.Web.Features.Training;

namespace Plate.Web.Tests;

/// <summary>An exercise done one arm at a time by choice (SPEC 5.2, 7).</summary>
public class OneSidedTests(AppFixture host) : IClassFixture<AppFixture>
{
    private static async Task<string> TextAsync(HttpClient client, string path) => WebUtility.HtmlDecode(await client.GetStringAsync(path)).Replace('\u00a0', ' ');

    private static Task<int> IdAsync(UserScope s, string name) => s.Db.Exercises.Where(e => e.Name == name && e.OwnerUserId == null).Select(e => e.Id).SingleAsync();

    private static Task<HttpResponseMessage> ChooseAsync(HttpClient client, string token, int exercise, bool oneSided, string returnUrl = "/train") =>
        AppFactory.PostAsync(client, $"/train/exercises/{exercise}/settings", token, new() { ["oneSided"] = oneSided ? "true" : "false", ["returnUrl"] = returnUrl });

    private static async Task<(int Session, int Slot)> StartAsync(UserScope s, int exercise)
    {
        var session = await s.Sessions.StartAsync(null, default);
        return (session.Id, await s.Sessions.AddExerciseAsync(session.Id, exercise, default));
    }

    [Fact]
    public async Task The_choice_counts_at_once_before_the_first_set_and_keeps_its_own_history()
    {
        var (client, id) = await host.App.SignedInUserAsync();
        await using var s = new UserScope(host.Db, id);
        var extension = await IdAsync(s, "Overhead dumbbell triceps extension");
        var token = await AppFactory.TokenAsync(client, "/train");
        // Both arms: 24 kg.
        var (first, slot) = await StartAsync(s, extension);
        for (var i = 0; i < 3; i++) await s.Sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), slot, 24, 10, null, false, null), default);
        await s.Sessions.FinishAsync(first, default);

        var (session, _) = await StartAsync(s, extension);
        var page = $"/train/sessions/{session}";
        (await TextAsync(client, page)).Should().Contain("Hold 25 kg").And.NotContain("name=\"repsRight\" placeholder=\"8");
        (await TextAsync(client, $"/train/exercises/{extension}/settings")).Should().Contain("One arm at a time");
        (await ChooseAsync(client, token, extension, true, page)).StatusCode.Should().Be(HttpStatusCode.Redirect);

        (await TextAsync(client, $"/train/exercises/{extension}/history?oneSided=true")).Should().Contain("No finished workouts done this way yet.");
        var one = await TextAsync(client, page);
        one.Should().MatchRegex("class=\"exercise [^\"]*unilateral").And.Contain("First time: pick a weight").And.NotContain("already has sets");
        s.Db.ChangeTracker.Clear();
        var current = await s.Db.SessionExercises.SingleAsync(e => e.SessionId == session);
        await s.Sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), current.Id, 12, 10, null, false, null, 9), default);
        await s.Sessions.FinishAsync(session, default);

        // An arm alone lifts less, which is no step back from both, nor a record over it later.
        var analytics = new TrainingAnalytics(s.Db, TimeProvider.System);
        (await analytics.E1rmSeriesAsync(extension, default)).Should().ContainSingle().Which.E1rmKg.Should().Be(15.6m);
        var oneArm = await TextAsync(client, $"/train/exercises/{extension}/history?oneSided=true");
        oneArm.Should().Contain("12 × 10/9").And.NotContain("24 × 10").And.Contain("have a history each");
        (await TextAsync(client, $"/train/exercises/{extension}/history?oneSided=false")).Should().Contain("24 × 10").And.NotContain("10/9");

        var (again, next) = await StartAsync(s, extension);
        await s.Sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), next, 14, 10, null, false, null, 10), default);
        s.Db.ChangeTracker.Clear();
        (await analytics.RecordsAsync(await s.Sessions.GetAsync(again, default), default)).Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new { E1rmKg = 18.7m, PreviousBestKg = 15.6m });
    }

    [Fact]
    public async Task Sets_already_logged_keep_their_way_and_the_page_says_when_it_changes()
    {
        var (client, id) = await host.App.SignedInUserAsync();
        await using var s = new UserScope(host.Db, id);
        var raise = await IdAsync(s, "Lateral raise");
        var token = await AppFactory.TokenAsync(client, "/train");
        var (session, slot) = await StartAsync(s, raise);
        await s.Sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), slot, 8, 12, null, false, null), default);

        await ChooseAsync(client, token, raise, true, $"/train/sessions/{session}");

        var page = await TextAsync(client, $"/train/sessions/{session}");
        page.Should().Contain("the change starts with the next one").And.NotMatchRegex("class=\"exercise [^\"]*unilateral");
        await s.Sessions.FinishAsync(session, default);
        var (_, next) = await StartAsync(s, raise);
        var item = await s.Db.SessionExercises.AsNoTracking().SingleAsync(e => e.Id == next);
        (item.IsUnilateral, item.DumbbellLoad).Should().Be((true, DumbbellLoad.Total), "one arm holds one dumbbell");
    }

    [Fact]
    public async Task A_page_that_does_not_ask_keeps_the_choice_and_a_barbell_is_not_asked()
    {
        var (client, id) = await host.App.SignedInUserAsync();
        var (other, _) = await host.App.SignedInUserAsync();
        await using var s = new UserScope(host.Db, id);
        var extension = await IdAsync(s, "Overhead dumbbell triceps extension");
        var token = await AppFactory.TokenAsync(client, "/train");
        await ChooseAsync(client, token, extension, true);

        await AppFactory.PostAsync(client, $"/train/exercises/{extension}/settings", token, new() { ["note"] = "slow", ["returnUrl"] = "/train" });
        (await s.Db.ExerciseSettings.AsNoTracking().SingleAsync()).Should().BeEquivalentTo(new { OneSided = true, Note = "slow" });
        (await client.GetStringAsync($"/train/exercises/{extension}/settings")).Should().MatchRegex("name=\"oneSided\"[^>]*checked");
        (await other.GetStringAsync($"/train/exercises/{extension}/settings")).Should().NotMatchRegex("name=\"oneSided\"[^>]*checked");

        await ChooseAsync(client, token, extension, false);
        (await s.Db.ExerciseSettings.AnyAsync()).Should().BeFalse("that is how the exercise is done anyway, so there is nothing to keep");
        (await client.GetStringAsync($"/train/exercises/{await IdAsync(s, "Bench press")}/settings")).Should().NotContain("oneSided");
        Regex.Count(await TextAsync(client, $"/train/exercises/{await IdAsync(s, "Leg press")}/settings"), "One leg at a time").Should().Be(1);
    }
}
