using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using FluentAssertions;
using Plate.Core.Domain;
using Plate.Core.Training;
using Plate.Web.Features.Analytics;
using Plate.Web.Features.Training;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Tests;

public class AnalyticsTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private sealed class CountReads : DbCommandInterceptor
    {
        public int Count => Commands.Count;
        public List<string> Commands { get; } = [];
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Commands.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }

    /// <summary>Logs one finished session of the template with the given working sets for the first exercise.</summary>
    private static async Task<int> SessionAsync(UserScope s, SessionService sessions, int templateId, params (decimal Kg, int Reps)[] sets)
    {
        var session = await sessions.StartAsync(templateId, default);
        session = await sessions.GetAsync(session.Id, default);
        await sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), session.Exercises[0].Id, 40, 10, null, true, null), default);
        foreach (var (kg, reps) in sets)
        {
            await sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), session.Exercises[0].Id, kg, reps, null, false, null), default);
        }

        await sessions.FinishAsync(session.Id, default);
        s.Db.ChangeTracker.Clear();
        return session.Id;
    }

    private async Task<(UserScope Scope, TestClock Clock, SessionService Sessions, TrainingAnalytics Analytics, int TemplateId)> SetupAsync()
    {
        var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var clock = new TestClock(new DateTimeOffset(2026, 9, 1, 8, 0, 0, TimeSpan.Zero));
        var sessions = new SessionService(s.Db, new Plate.Web.Data.FixedCurrentUser(s.UserId), new Plate.Web.Features.Profile.ProfileLookup(s.Db), clock);
        var bench = await s.Db.Exercises.FirstAsync(e => e.Name == "Bench press");
        var template = await s.Templates.CreateAsync("Upper A", default);
        await s.Templates.AddExerciseAsync(template.Id, bench.Id, default);
        return (s, clock, sessions, new TrainingAnalytics(s.Db, clock), template.Id);
    }

    [Fact]
    public async Task Pull_ups_use_the_last_weigh_in_by_the_workout_day()
    {
        var (scope, _, sessions, analytics, _) = await SetupAsync();
        await using var s = scope;
        s.Db.Bodyweights.AddRange(
            new BodyweightEntry { UserId = s.UserId, WeightKg = 80, Date = new(2026, 8, 31) },
            new BodyweightEntry { UserId = s.UserId, WeightKg = 85, Date = new(2026, 9, 2) });
        await s.Db.SaveChangesAsync();
        var pull = await s.Db.Exercises.SingleAsync(e => e.Name == "Pull-up");
        var workout = await sessions.StartAsync(null, default);
        var slot = await sessions.AddExerciseAsync(workout.Id, pull.Id, default);
        await sessions.LogSetAsync(new(Guid.NewGuid(), slot, 0, 1, null, false, null), default);
        await sessions.FinishAsync(workout.Id, default);
        (await analytics.E1rmSeriesAsync(pull.Id, default)).Single().E1rmKg.Should().Be(80);
        (await analytics.ExercisesWithHistoryAsync(default)).Single().HasE1rm.Should().BeTrue();
    }

    [Fact]
    public async Task Suggestion_uses_the_previous_sessions_of_that_exercise()
    {
        var (s, clock, sessions, _, templateId) = await SetupAsync();
        await using var _ = s;

        await SessionAsync(s, sessions, templateId, (80, 12), (80, 12), (80, 12));
        for (var skip = 0; skip < 4; skip++)
        {
            clock.Now = clock.Now.AddDays(1);
            await SessionAsync(s, sessions, templateId); // warm-ups only
        }
        clock.Now = clock.Now.AddDays(2);
        var current = await sessions.GetAsync((await sessions.StartAsync(templateId, default)).Id, default);

        // Six slots must share one history read even when they refer to different lifts.
        var benchId = current.Exercises[0].ExerciseId;
        var extra = await s.Db.Exercises.Where(e => e.Id != benchId).Take(5).Select(e => e.Id).ToListAsync();
        await sessions.AddExercisesAsync(current.Id, extra, default);
        s.Db.ChangeTracker.Clear();
        current = await sessions.GetAsync(current.Id, default);
        var reads = new CountReads();
        await using var counted = fixture.CreateContext(s.UserId, null, reads);
        var guidance = await new TrainingAnalytics(counted, clock).GuidanceAsync(current, default);
        reads.Count.Should().Be(1);
        guidance.Suggestions.Should().HaveCount(6);
        guidance.LastTime[current.Exercises[0].Id].Should().HaveCount(3);
        var suggestion = guidance.Suggestions[current.Exercises[0].Id];

        suggestion!.Kind.Should().Be(ProgressionKind.Progress);
        suggestion.Sets[0].WeightKg.Should().Be(82.5m);
    }

    [Fact]
    public async Task First_time_doing_an_exercise_has_no_suggestion_and_no_record()
    {
        var (s, _, sessions, analytics, templateId) = await SetupAsync();
        await using var __ = s;

        var id = await SessionAsync(s, sessions, templateId, (60, 10));
        var session = await sessions.GetAsync(id, default);

        (await analytics.GuidanceAsync(session, default)).Suggestions.Values.Should().ContainSingle().Which.Should().BeNull();
        (await analytics.RecordsAsync(session, default)).Should().BeEmpty();
    }

    [Fact]
    public async Task Records_compare_against_earlier_sessions_only()
    {
        var (s, clock, sessions, analytics, templateId) = await SetupAsync();
        await using var _ = s;

        await SessionAsync(s, sessions, templateId, (80, 10));      // 106.7
        clock.Now = clock.Now.AddDays(2);
        var better = await SessionAsync(s, sessions, templateId, (85, 8));   // 107.7
        clock.Now = clock.Now.AddDays(2);
        var worse = await SessionAsync(s, sessions, templateId, (70, 10));   // 93.3

        var records = await analytics.RecordsAsync(await sessions.GetAsync(better, default), default);
        records.Should().ContainSingle().Which.Should().Be(new PersonalRecord("Bench press", 107.7m, 106.7m));
        (await analytics.RecordsAsync(await sessions.GetAsync(worse, default), default)).Should().BeEmpty();
    }

    [Fact]
    public async Task E1rm_series_has_one_point_per_session_in_order()
    {
        var (s, clock, sessions, analytics, templateId) = await SetupAsync();
        await using var _ = s;
        var bench = await s.Db.Exercises.FirstAsync(e => e.Name == "Bench press");

        await SessionAsync(s, sessions, templateId, (80, 10), (85, 5));
        clock.Now = clock.Now.AddDays(3);
        await SessionAsync(s, sessions, templateId, (82.5m, 10));

        var series = await analytics.E1rmSeriesAsync(bench.Id, default);
        series.Select(p => p.E1rmKg).Should().Equal(106.7m, 110m);
        series.Select(p => p.Date).Should().Equal(new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 4));
    }

    [Fact]
    public async Task A_queued_set_keeps_the_time_it_was_done_unless_the_clock_is_implausible()
    {
        var (s, clock, sessions, _, templateId) = await SetupAsync();
        await using var __ = s;
        var session = await sessions.GetAsync((await sessions.StartAsync(templateId, default)).Id, default);
        var exId = session.Exercises[0].Id;
        clock.Now = clock.Now.AddMinutes(30);

        var done = clock.Now.AddMinutes(-10);
        (await sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), exId, 80, 8, null, false, done), default))
            .CompletedAt.Should().Be(done);

        (await sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), exId, 80, 8, null, false, clock.Now.AddHours(3)), default))
            .CompletedAt.Should().Be(clock.Now, "a phone clock in the future is not trusted");
        (await sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), exId, 80, 8, null, false, clock.Now.AddDays(-2)), default))
            .CompletedAt.Should().Be(clock.Now, "a time before the session started is not trusted");
    }

    [Fact]
    public async Task Exercises_with_history_filters_warmups_deletions_other_users_and_computes_e1rm_flags_with_exists()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        await using var other = new UserScope(fixture, await fixture.CreateUserAsync());
        var clock = new TestClock(new DateTimeOffset(2026, 9, 1, 8, 0, 0, TimeSpan.Zero));
        var sessions = new SessionService(s.Db, new Plate.Web.Data.FixedCurrentUser(s.UserId), new Plate.Web.Features.Profile.ProfileLookup(s.Db), clock);
        var otherSessions = new SessionService(other.Db, new Plate.Web.Data.FixedCurrentUser(other.UserId), new Plate.Web.Features.Profile.ProfileLookup(other.Db), clock);

        var shared = await s.Db.Exercises
            .Where(e => new[] { "Bench press", "Squat", "Deadlift", "Pull-up", "Barbell row", "Overhead press", "Leg press", "Barbell curl" }.Contains(e.Name))
            .ToDictionaryAsync(e => e.Name);

        var customActive = new Exercise { Name = "A's Cable Fly", PrimaryMuscle = Muscle.Chest, Equipment = Equipment.Cable, OwnerUserId = s.UserId };
        var customArchived = new Exercise { Name = "A's Old Press", PrimaryMuscle = Muscle.Shoulders, Equipment = Equipment.Dumbbell, OwnerUserId = s.UserId };
        var customUnused = new Exercise { Name = "A's Never Done", PrimaryMuscle = Muscle.Biceps, Equipment = Equipment.Other, OwnerUserId = s.UserId };
        s.Db.Exercises.AddRange(customActive, customArchived, customUnused);
        await s.Db.SaveChangesAsync();

        var otherCustom = new Exercise { Name = "B's Secret Lift", PrimaryMuscle = Muscle.Back, Equipment = Equipment.Other, OwnerUserId = other.UserId };
        other.Db.Exercises.Add(otherCustom);
        await other.Db.SaveChangesAsync();

        // User A session covering every boundary: working e1RM (1 & 12 reps), warmup-only, zero weight, >12 reps,
        // soft-deleted set, soft-deleted exercise, mixed soft-deleted/warmup e1RM + non-e1RM working set, custom & archived custom.
        var session = await sessions.StartAsync(null, default);
        await sessions.AddExercisesAsync(session.Id, [
            shared["Bench press"].Id,
            shared["Squat"].Id,
            shared["Deadlift"].Id,
            shared["Pull-up"].Id,
            shared["Barbell row"].Id,
            shared["Overhead press"].Id,
            shared["Leg press"].Id,
            shared["Barbell curl"].Id,
            customActive.Id,
            customArchived.Id,
        ], default);
        session = await sessions.GetAsync(session.Id, default);
        var byExercise = session.Exercises.ToDictionary(e => e.ExerciseId, e => e.Id);

        await sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), byExercise[shared["Bench press"].Id], 80, 1, null, false, null), default);
        await sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), byExercise[shared["Squat"].Id], 60, 12, null, false, null), default);
        await sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), byExercise[shared["Deadlift"].Id], 100, 5, null, true, null), default); // warmup only
        await sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), byExercise[shared["Pull-up"].Id], 0, 8, null, false, null), default); // bodyweight, WeightKg == 0
        await sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), byExercise[shared["Barbell row"].Id], 50, 13, null, false, null), default); // >12 reps
        var deletedSet = await sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), byExercise[shared["Overhead press"].Id], 45, 8, null, false, null), default);
        await sessions.DeleteSetAsync(deletedSet.Id, default);
        await sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), byExercise[shared["Leg press"].Id], 120, 10, null, false, null), default);
        await sessions.RemoveExerciseAsync(byExercise[shared["Leg press"].Id], default);
        await sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), byExercise[shared["Barbell curl"].Id], 12, 8, null, true, null), default); // warmup e1RM
        var deletedCurl = await sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), byExercise[shared["Barbell curl"].Id], 15, 8, null, false, null), default);
        await sessions.DeleteSetAsync(deletedCurl.Id, default);
        await sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), byExercise[shared["Barbell curl"].Id], 10, 15, null, false, null), default); // working, >12 reps
        await sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), byExercise[customActive.Id], 15, 10, null, false, null), default);
        await sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), byExercise[customArchived.Id], 20, 15, null, false, null), default);
        await sessions.FinishAsync(session.Id, default);
        customArchived.IsArchived = true;
        await s.Db.SaveChangesAsync();

        // User B logs weighted e1RM sets on Pull-up, Deadlift, and B's custom exercise; none may leak to User A.
        var otherSession = await otherSessions.StartAsync(null, default);
        await otherSessions.AddExercisesAsync(otherSession.Id, [shared["Pull-up"].Id, shared["Deadlift"].Id, otherCustom.Id], default);
        otherSession = await otherSessions.GetAsync(otherSession.Id, default);
        foreach (var ex in otherSession.Exercises)
        {
            await otherSessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), ex.Id, 40, 5, null, false, null), default);
        }
        await otherSessions.FinishAsync(otherSession.Id, default);

        var reads = new CountReads();
        await using var counted = fixture.CreateContext(s.UserId, null, reads);
        var options = await new TrainingAnalytics(counted, clock).ExercisesWithHistoryAsync(default);

        options.Should().BeEquivalentTo([
            new ExerciseOption(shared["Bench press"].Id, "Bench press", IsCustom: false, HasE1rm: true),
            new ExerciseOption(shared["Squat"].Id, "Squat", IsCustom: false, HasE1rm: true),
            new ExerciseOption(shared["Pull-up"].Id, "Pull-up", IsCustom: false, HasE1rm: false),
            new ExerciseOption(shared["Barbell row"].Id, "Barbell row", IsCustom: false, HasE1rm: false),
            new ExerciseOption(shared["Barbell curl"].Id, "Barbell curl", IsCustom: false, HasE1rm: false),
            new ExerciseOption(customActive.Id, "A's Cable Fly", IsCustom: true, HasE1rm: true),
            new ExerciseOption(customArchived.Id, "A's Old Press", IsCustom: true, HasE1rm: false),
        ]);

        reads.Count.Should().Be(1);
        reads.Commands[0].Should().Contain("FROM \"Exercises\"").And.Contain("EXISTS").And.NotContain("GROUP BY");
    }

    [Fact]
    public async Task Switching_to_bodyweight_does_not_repeat_the_old_weight_as_added_weight()
    {
        var (scope, clock, sessions, analytics, _) = await SetupAsync();
        await using var s = scope;
        var ex = await s.Exercises.CreateAsync("Custom press", Muscle.Chest, Equipment.Machine, [], false, default);
        var template = await s.Templates.CreateAsync("Press", default);
        await s.Templates.AddExerciseAsync(template.Id, ex.Id, default);
        await SessionAsync(s, sessions, template.Id, (60, 10));
        clock.Now = clock.Now.AddDays(1);
        await s.Exercises.UpdateAsync(ex.Id, ex.Name, ex.PrimaryMuscle, ex.Equipment, [], false, default, bodyweight: true);
        var current = await sessions.GetAsync((await sessions.StartAsync(template.Id, default)).Id, default);
        var guidance = await analytics.GuidanceAsync(current, default);
        guidance.LastTime.Should().BeEmpty();
        guidance.Suggestions.Values.Single().Should().BeNull();
    }

    [Fact]
    public async Task Switching_from_total_to_each_hand_does_not_repeat_the_combined_weight()
    {
        var (scope, clock, sessions, analytics, _) = await SetupAsync();
        await using var s = scope;
        var press = await s.Db.Exercises.SingleAsync(e => e.Name == "Dumbbell bench press");
        var template = await s.Templates.CreateAsync("Press", default);
        await s.Templates.AddExerciseAsync(template.Id, press.Id, default);
        await s.ExerciseSettings.SaveAsync(press.Id, null, null, null, default, DumbbellLoad.Total);
        await SessionAsync(s, sessions, template.Id, (40, 9));
        clock.Now = clock.Now.AddDays(1);
        await s.ExerciseSettings.SaveAsync(press.Id, null, null, null, default, DumbbellLoad.PerHand);
        var current = await sessions.GetAsync((await sessions.StartAsync(template.Id, default)).Id, default);
        var guidance = await analytics.GuidanceAsync(current, default);
        guidance.Suggestions.Values.Single().Should().BeNull();
        guidance.LastTime.Should().BeEmpty();
    }
}
