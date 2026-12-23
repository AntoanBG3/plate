using System.Net;
using FluentAssertions;
using Plate.Core.Domain;
using Plate.Core.Time;
using Plate.Web.Features.Profile;
using Plate.Web.Features.Training;

namespace Plate.Web.Tests;

/// <summary>Which weight a workout's burned calories are for, and where they show (SPEC 14.8).</summary>
public class WorkoutEnergyTests(PostgresFixture fixture) : IDisposable, IClassFixture<PostgresFixture>
{
    private readonly AppFactory app = new(fixture);

    public void Dispose() => app.Dispose();

    private static DateOnly Today => UserClock.Today(DateTimeOffset.UtcNow, UserProfile.DefaultTimeZoneId);

    /// <summary>One hour, starting this many days before now.</summary>
    private static (DateTimeOffset Start, DateTimeOffset End) Workout(int daysAgo) =>
        (DateTimeOffset.UtcNow.AddDays(-daysAgo).AddHours(-1), DateTimeOffset.UtcNow.AddDays(-daysAgo));

    private static WorkoutEnergy Energy(UserScope s) => new(s.Bodyweights, new ProfileService(s.Db, TimeProvider.System));

    [Fact]
    public async Task It_is_for_the_last_weight_measured_by_that_day()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var (start, end) = Workout(5);
        (await Energy(s).KcalAsync(start, end, default)).Should().BeNull("there is no weight to calculate with");

        await s.Bodyweights.SetAsync(Today.AddDays(-7), 80, default);
        (await Energy(s).KcalAsync(start, end, default)).Should().Be(280); // 3.5 × 80 × 1 h

        await s.Bodyweights.SetAsync(Today.AddDays(-1), 100, default);
        (await Energy(s).KcalAsync(start, end, default)).Should().Be(280, "a later weight doesn't change an old workout");
        var (oldStart, oldEnd) = Workout(20);
        (await Energy(s).KcalAsync(oldStart, oldEnd, default)).Should().Be(280, "before the first weigh-in, that one is used");
        (await Energy(s).KcalAsync(start, null, default)).Should().BeNull("the workout isn't finished");
    }

    [Fact]
    public async Task Finished_workouts_show_it_in_the_summary_the_history_and_on_Today()
    {
        var (client, userId) = await app.SignedInUserAsync();
        await using var s = new UserScope(fixture, userId);
        var end = DateTimeOffset.UtcNow;
        var session = new WorkoutSession { UserId = userId, StartedAt = end.AddMinutes(-30), EndedAt = end };
        s.Db.Sessions.Add(session);
        await s.Db.SaveChangesAsync();
        async Task<string> PageAsync(string path) => WebUtility.HtmlDecode(await client.GetStringAsync(path));
        (await PageAsync($"/train/sessions/{session.Id}/summary")).Should().NotContain("data-burned");

        await s.Bodyweights.SetAsync(Today, 80, default);

        // 3.5 × 80 × 0.5 h
        (await PageAsync($"/train/sessions/{session.Id}/summary")).Should().Contain("data-count=\"140\"").And.Contain("kcal burned");
        (await PageAsync("/train/history")).Should().Contain("30 min · 140 kcal");
        (await PageAsync("/today")).Should().Contain("0 sets · 140 kcal");
    }
}
