using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Plate.Core.Domain;
using Plate.Web.Data;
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
}
