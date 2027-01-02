using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Plate.Core.Domain;
using Plate.Web.Data;
using Plate.Web.Data.Seed;
using Plate.Web.Features.Analysis;
using Plate.Web.Features.Body;
using Plate.Web.Features.Profile;

namespace Plate.Web.Tests;

public class LoadMigrationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Recalculates_the_same_past_report_from_the_local_days_weight_and_seed_defaults()
    {
        var connection = await fixture.CopyDatabaseAsync();
        await using var db = fixture.CreateContext("a", connection);
        db.Users.Add(new AppUser { Id = "a", UserName = "a@test" });
        db.Profiles.Add(new UserProfile { UserId = "a" });
        var day = new DateOnly(2026, 8, 1);
        db.Bodyweights.AddRange(new BodyweightEntry { UserId = "a", Date = day, WeightKg = 82 },
            new BodyweightEntry { UserId = "a", Date = day.AddDays(1), WeightKg = 90 });
        var start = new DateTimeOffset(2026, 7, 31, 22, 0, 0, TimeSpan.Zero);
        var workout = new WorkoutSession { UserId = "a", StartedAt = start, EndedAt = start.AddHours(1) };
        foreach (var (name, kg) in new[] { ("Pull-up", 0), ("Dumbbell bench press", 20), ("Dumbbell row", 15) })
        {
            workout.Exercises.Add(new SessionExercise
            {
                ExerciseId = await db.Exercises.Where(e => e.Name == name).Select(e => e.Id).SingleAsync(),
                SortOrder = workout.Exercises.Count,
                Sets = [new SetEntry { ClientId = Guid.NewGuid(), WeightKg = kg, Reps = 10, CompletedAt = start }],
            });
        }
        db.Sessions.Add(workout);
        await db.SaveChangesAsync();
        var body = new BodyweightService(db, new FixedCurrentUser("a"));
        var reports = new ReportService(db, new ProfileService(db, TimeProvider.System), body, new BodyAnalytics(db, body));
        var query = new ReportQuery(day, day);
        (await reports.GetAsync(query, default)).Training.TonnageKg.Should().Be(350);

        db.ChangeTracker.Clear();
        await db.GetService<IMigrator>().MigrateAsync("WorkoutsOnToday");
        await db.Database.MigrateAsync();
        (await reports.GetAsync(query, default)).Training.TonnageKg.Should().Be(1520);
        (await db.Sets.SumAsync(s => s.WeightKg)).Should().Be(35);
    }

    [Fact]
    public async Task Bench_dips_already_logged_count_their_share_of_the_bodyweight_of_that_day()
    {
        var connection = await fixture.CopyDatabaseAsync();
        await using var db = fixture.CreateContext("a", connection);
        db.Users.Add(new AppUser { Id = "a", UserName = "a@test" });
        db.Profiles.Add(new UserProfile { UserId = "a" });
        var day = new DateOnly(2026, 8, 1);
        db.Bodyweights.AddRange(new BodyweightEntry { UserId = "a", Date = day, WeightKg = 80 },
            new BodyweightEntry { UserId = "a", Date = day.AddDays(1), WeightKg = 90 });
        var own = new Exercise { Name = "Bench dip", Equipment = Equipment.Bodyweight, PrimaryMuscle = Muscle.Triceps, OwnerUserId = "a" };
        db.Exercises.Add(own);
        await db.SaveChangesAsync();
        var shared = await db.Exercises.SingleAsync(e => e.Name == "Bench dip" && e.OwnerUserId == null);
        shared.BodyweightShare.Should().Be(.65m, "a new library has the same share as a migrated one");
        var start = new DateTimeOffset(2026, 8, 1, 9, 0, 0, TimeSpan.Zero);
        SessionExercise Done(int exercise, int order) => new()
        {
            ExerciseId = exercise,
            SortOrder = order,
            Sets = [new SetEntry { ClientId = Guid.NewGuid(), WeightKg = 5, Reps = 10, CompletedAt = start }],
        };
        db.Sessions.Add(new WorkoutSession { UserId = "a", StartedAt = start, EndedAt = start.AddHours(1), Exercises = [Done(shared.Id, 0), Done(own.Id, 1)] });
        await db.SaveChangesAsync();

        db.ChangeTracker.Clear();
        await db.GetService<IMigrator>().MigrateAsync("ExerciseOneSided");
        (await db.Exercises.AsNoTracking().SingleAsync(e => e.Id == shared.Id)).BodyweightShare.Should().BeNull();
        await db.Database.MigrateAsync();

        (await db.Exercises.AsNoTracking().SingleAsync(e => e.Id == shared.Id)).BodyweightShare.Should().Be(.65m);
        var logged = await db.SessionExercises.AsNoTracking().OrderBy(e => e.SortOrder).ToListAsync();
        logged.Select(e => (e.BodyweightShare, e.BodyweightKg)).Should().Equal((.65m, 80m), (null, null));
        var body = new BodyweightService(db, new FixedCurrentUser("a"));
        var reports = new ReportService(db, new ProfileService(db, TimeProvider.System), body, new BodyAnalytics(db, body));
        (await reports.GetAsync(new ReportQuery(day, day), default)).Training.TonnageKg.Should().Be(10 * (.65m * 80 + 5) + 10 * 5);
    }

    [Fact]
    public async Task A_migrated_library_and_what_is_logged_get_the_same_shares_as_a_new_library()
    {
        var connection = await fixture.CopyDatabaseAsync();
        await using var db = fixture.CreateContext("a", connection);
        db.Users.Add(new AppUser { Id = "a", UserName = "a@test" });
        db.Bodyweights.Add(new BodyweightEntry { UserId = "a", Date = new DateOnly(2026, 8, 1), WeightKg = 80 });
        var start = new DateTimeOffset(2026, 8, 1, 9, 0, 0, TimeSpan.Zero);
        var library = await db.Exercises.AsNoTracking().Where(e => e.OwnerUserId == null).OrderBy(e => e.Id).ToListAsync();
        db.Sessions.Add(new WorkoutSession
        {
            UserId = "a", StartedAt = start, EndedAt = start.AddHours(1),
            Exercises = [.. library.Select((e, i) => new SessionExercise
            {
                ExerciseId = e.Id, SortOrder = i, BodyweightShare = e.BodyweightShare, BodyweightKg = e.BodyweightShare == null ? null : 80,
            })],
        });
        await db.SaveChangesAsync();
        async Task<Dictionary<string, decimal?>> SharesAsync() => await db.Exercises.AsNoTracking()
            .Where(e => e.OwnerUserId == null).ToDictionaryAsync(e => e.Name, e => e.BodyweightShare);

        db.ChangeTracker.Clear();
        await db.GetService<IMigrator>().MigrateAsync("BenchDipBodyweight");
        var before = await SharesAsync();
        before["Crunch"].Should().BeNull();
        before["Hanging leg raise"].Should().Be(1);
        before["Bench dip"].Should().Be(.65m);
        await db.Database.MigrateAsync();

        (await SharesAsync()).Should().BeEquivalentTo(ExerciseSeed.All().ToDictionary(e => e.Name, e => e.BodyweightShare));
        var logged = await db.SessionExercises.AsNoTracking().Include(e => e.Exercise).ToListAsync();
        logged.Should().HaveCount(library.Count).And.OnlyContain(e => e.BodyweightShare == e.Exercise.BodyweightShare
            && e.BodyweightKg == (e.Exercise.BodyweightShare == null ? null : (decimal?)80));
    }
}
