using System.Net;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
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

    private static WorkoutEnergy Energy(UserScope s) => new(s.Db, s.Bodyweights, new ProfileService(s.Db, TimeProvider.System));

    /// <summary>A workout of one hour with nothing logged, this many days ago.</summary>
    private static async Task<WorkoutSession> WorkoutAsync(UserScope s, int daysAgo, bool finished = true)
    {
        var end = DateTimeOffset.UtcNow.AddDays(-daysAgo);
        var session = new WorkoutSession { UserId = s.UserId, StartedAt = end.AddHours(-1), EndedAt = finished ? end : null };
        s.Db.Sessions.Add(session);
        await s.Db.SaveChangesAsync();
        return session;
    }

    private static async Task<int?> KcalAsync(UserScope s, WorkoutSession session) =>
        (await Energy(s).ForAsync([session.Id], default)).GetValueOrDefault(session.Id)?.Kcal;

    [Fact]
    public async Task It_is_for_the_last_weight_measured_by_that_day()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var workout = await WorkoutAsync(s, 5);
        (await KcalAsync(s, workout)).Should().BeNull("there is no weight to calculate with");

        await s.Bodyweights.SetAsync(Today.AddDays(-7), 80, default);
        (await KcalAsync(s, workout)).Should().Be(280); // 3.5 × 80 × 1 h

        await s.Bodyweights.SetAsync(Today.AddDays(-1), 100, default);
        (await KcalAsync(s, workout)).Should().Be(280, "a later weight doesn't change an old workout");
        (await KcalAsync(s, await WorkoutAsync(s, 20))).Should().Be(280, "before the first weigh-in, that one is used");
        (await KcalAsync(s, await WorkoutAsync(s, 0, finished: false))).Should().BeNull("the workout isn't finished");
    }

    [Fact]
    public async Task Each_kind_of_exercise_counts_its_own_way()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        await s.Bodyweights.SetAsync(Today, 80, default);
        async Task<SessionExercise> DoneAsync(string name, params SetEntry[] sets) => new()
        {
            ExerciseId = (await s.Db.Exercises.SingleAsync(e => e.Name == name)).Id,
            Sets = [.. sets.Select((set, i) => { set.SetNumber = i + 1; set.ClientId = Guid.NewGuid(); set.CompletedAt = DateTimeOffset.UtcNow; return set; })],
        };
        var end = DateTimeOffset.UtcNow;
        var session = new WorkoutSession
        {
            UserId = s.UserId,
            StartedAt = end.AddHours(-1),
            EndedAt = end,
            Exercises =
            [
                await DoneAsync("Squat", new SetEntry { WeightKg = 80, Reps = 8 }, new SetEntry { WeightKg = 80, Reps = 8 }),
                await DoneAsync("Running", new SetEntry { DurationSeconds = 20 * 60 }),
                await DoneAsync("Hamstring stretch", new SetEntry { DurationSeconds = 5 * 60 }, new SetEntry { DurationSeconds = 5 * 60 }),
            ],
        };
        s.Db.Sessions.Add(session);
        await s.Db.SaveChangesAsync();

        var burned = (await Energy(s).ForAsync([session.Id], default))[session.Id];

        // 8.5 × 80 × 20/60 = 226.67, 2.3 × 80 × 10/60 = 30.67, and the squats the other half hour: 3.5 × 80 × 0.5 = 140
        session.Exercises.Select(e => burned.ByExercise[e.Id]).Should().Equal(140, 227, 31);
        burned.Kcal.Should().Be(397);
    }

    [Fact]
    public async Task Another_person_workout_is_not_calculated()
    {
        await using var owner = new UserScope(fixture, await fixture.CreateUserAsync());
        await using var other = new UserScope(fixture, await fixture.CreateUserAsync());
        await other.Bodyweights.SetAsync(Today, 80, default);
        var workout = await WorkoutAsync(owner, 1);

        (await Energy(other).ForAsync([workout.Id], default)).Should().BeEmpty();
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
