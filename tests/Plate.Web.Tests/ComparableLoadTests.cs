using System.Net;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Plate.Core.Domain;
using Plate.Core.Time;
using Plate.Web.Features.Analytics;
using Plate.Web.Features.Training;

namespace Plate.Web.Tests;

/// <summary>A change in how a weight is counted is neither progress nor a step back (SPEC 5.2).</summary>
public class ComparableLoadTests(AppFixture host) : IClassFixture<AppFixture>
{
    private static async Task<string> TextAsync(HttpClient client, string path) => WebUtility.HtmlDecode(await client.GetStringAsync(path)).Replace('\u00a0', ' ');

    private static Task<int> IdAsync(UserScope s, string name) => s.Db.Exercises.Where(e => e.Name == name && e.OwnerUserId == null).Select(e => e.Id).SingleAsync();

    private static Task<HttpResponseMessage> CountAsync(HttpClient client, string token, int exercise, DumbbellLoad load, string returnUrl = "/train") =>
        AppFactory.PostAsync(client, $"/train/exercises/{exercise}/settings", token, new() { ["dumbbellLoad"] = load.ToString(), ["returnUrl"] = returnUrl });

    private static async Task<(int Session, int Slot)> StartAsync(UserScope s, int exercise)
    {
        var session = await s.Sessions.StartAsync(null, default);
        return (session.Id, await s.Sessions.AddExerciseAsync(session.Id, exercise, default));
    }

    /// <summary>One finished workout with one set; the records its summary shows.</summary>
    private static async Task<List<PersonalRecord>> DoneAsync(UserScope s, int exercise, decimal kg, int reps)
    {
        var (session, slot) = await StartAsync(s, exercise);
        await s.Sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), slot, kg, reps, null, false, null), default);
        await s.Sessions.FinishAsync(session, default);
        s.Db.ChangeTracker.Clear();
        return await new TrainingAnalytics(s.Db, TimeProvider.System).RecordsAsync(await s.Sessions.GetAsync(session, default), default);
    }

    [Fact]
    public async Task Counting_two_dumbbells_together_is_no_record_and_the_best_reads_in_the_new_way()
    {
        var (client, id) = await host.App.SignedInUserAsync();
        await using var s = new UserScope(host.Db, id);
        var press = await IdAsync(s, "Dumbbell bench press");
        var token = await AppFactory.TokenAsync(client, "/train");
        await DoneAsync(s, press, 20, 10);

        await CountAsync(client, token, press, DumbbellLoad.Total);
        (await DoneAsync(s, press, 40, 10)).Should().BeEmpty("20 kg in each hand is 40 kg together");
        (await DoneAsync(s, press, 42, 10)).Should().ContainSingle().Which.Should().BeEquivalentTo(new { E1rmKg = 56m, PreviousBestKg = 53.3m });
        var analytics = new TrainingAnalytics(s.Db, TimeProvider.System);
        (await analytics.E1rmSeriesAsync(press, default)).Select(p => p.E1rmKg).Should().Equal(53.3m, 53.3m, 56m);

        await CountAsync(client, token, press, DumbbellLoad.PerHand);
        (await DoneAsync(s, press, 22, 10)).Should().ContainSingle("it is 44 kg together").Which.PreviousBestKg.Should().Be(28);
        (await analytics.E1rmSeriesAsync(press, default)).Select(p => p.E1rmKg).Should().Equal(26.7m, 26.7m, 28m, 29.3m);
        var page = await TextAsync(client, $"/train/exercises/{press}/history?oneSided=false&load=Total");
        page.Should().Contain("58.7").And.Contain("<b>44</b>").And.Contain("22 × 10", "the workouts read as they were typed");
        (await TextAsync(client, $"/train/exercises/{press}/history?oneSided=false&load=PerHand")).Should().Contain("29.3").And.Contain("<b>22</b>");
    }

    [Fact]
    public async Task The_first_weigh_in_is_no_record_on_a_bodyweight_exercise()
    {
        var (_, id) = await host.App.SignedInUserAsync();
        await using var s = new UserScope(host.Db, id);
        var pullUp = await IdAsync(s, "Pull-up");
        await DoneAsync(s, pullUp, 10, 5);

        s.Db.Bodyweights.Add(new() { UserId = id, Date = UserClock.Today(DateTimeOffset.UtcNow, UserProfile.DefaultTimeZoneId), WeightKg = 80 });
        await s.Db.SaveChangesAsync();

        (await DoneAsync(s, pullUp, 10, 5)).Should().BeEmpty("the workout before didn't know the bodyweight");
        (await DoneAsync(s, pullUp, 12, 5)).Should().ContainSingle().Which.PreviousBestKg.Should().Be(105);
    }

    [Fact]
    public async Task How_dumbbells_count_changes_in_the_running_workout_until_its_first_set()
    {
        var (client, id) = await host.App.SignedInUserAsync();
        await using var s = new UserScope(host.Db, id);
        var press = await IdAsync(s, "Dumbbell bench press");
        var token = await AppFactory.TokenAsync(client, "/train");
        var (session, slot) = await StartAsync(s, press);
        var page = $"/train/sessions/{session}";

        await CountAsync(client, token, press, DumbbellLoad.Total, page);
        (await TextAsync(client, page)).Should().NotContain("already has sets");
        (await s.Db.SessionExercises.AsNoTracking().SingleAsync(e => e.Id == slot)).DumbbellLoad.Should().Be(DumbbellLoad.Total);

        s.Db.ChangeTracker.Clear();
        await s.Sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), slot, 40, 10, null, false, null), default);
        await CountAsync(client, token, press, DumbbellLoad.PerHand, page);
        (await TextAsync(client, page)).Should().Contain("the change starts with the next one");
        (await s.Db.SessionExercises.AsNoTracking().SingleAsync(e => e.Id == slot)).DumbbellLoad.Should().Be(DumbbellLoad.Total, "its sets were typed that way");
    }
}
