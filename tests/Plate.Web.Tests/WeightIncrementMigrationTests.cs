using FluentAssertions;
using Plate.Core.Domain;
using Plate.Web.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Plate.Web.Tests;

/// <summary>Moving the weight increase off template exercises keeps what each user had set, on a database of its own.</summary>
public class WeightIncrementMigrationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Template_increases_move_to_the_users_exercise_settings()
    {
        var connection = await fixture.NewDatabaseAsync("weight_increment_migration");
        await using (var db = fixture.CreateContext(null, connection))
        {
            await db.GetService<IMigrator>().MigrateAsync("DefaultWorkingSets");
            db.Users.AddRange(
                new AppUser { Id = "a", UserName = "a@test", Email = "a@test", NormalizedUserName = "A@TEST", NormalizedEmail = "A@TEST" },
                new AppUser { Id = "b", UserName = "b@test", Email = "b@test", NormalizedUserName = "B@TEST", NormalizedEmail = "B@TEST" });
            await db.SaveChangesAsync();
            // The model has columns this schema doesn't have yet, so the rest is written in SQL.
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO "Exercises" ("Id", "Name", "PrimaryMuscle", "SecondaryMuscles", "Equipment", "IsArchived") VALUES
                    (1, 'Bench press', 'Chest', '{{}}', 'Barbell', false), (2, 'Curl', 'Biceps', '{{}}', 'Barbell', false), (3, 'Squat', 'Quads', '{{}}', 'Barbell', false);
                INSERT INTO "Templates" ("Id", "UserId", "Name", "SortOrder", "IsArchived") VALUES
                    (10, 'a', 'Upper A', 0, false), (11, 'a', 'Upper B', 1, false), (12, 'b', 'Push', 0, false);
                INSERT INTO "TemplateExercises" ("TemplateId", "ExerciseId", "SortOrder", "RepMin", "RepMax", "WeightIncrementKg", "DeletedAt") VALUES
                    (10, 1, 0, 8, 12, 1.25, NULL),
                    (11, 1, 0, 8, 12, 2, NULL),
                    (11, 2, 1, 8, 12, 0.5, now()),
                    (10, 2, 1, 8, 12, 1, NULL),
                    (10, 3, 2, 8, 12, NULL, NULL),
                    (12, 1, 0, 8, 12, 40, NULL);
                INSERT INTO "ExerciseSettings" ("UserId", "ExerciseId", "Note") VALUES ('a', 1, 'arch back');
                """);
        }

        await using (var db = fixture.CreateContext(null, connection))
        {
            await db.Database.MigrateAsync();
            var settings = await db.ExerciseSettings.IgnoreQueryFilters()
                .OrderBy(s => s.UserId).ThenBy(s => s.ExerciseId)
                .Select(s => new { s.UserId, s.ExerciseId, s.Note, s.WeightIncrementKg })
                .ToListAsync();

            settings.Should().BeEquivalentTo(new[]
            {
                // The newest template wins; an existing note stays.
                new { UserId = "a", ExerciseId = 1, Note = (string?)"arch back", WeightIncrementKg = (decimal?)2m },
                // A live template row beats a newer removed one.
                new { UserId = "a", ExerciseId = 2, Note = (string?)null, WeightIncrementKg = (decimal?)1m },
                // Clamped into the settings limits.
                new { UserId = "b", ExerciseId = 1, Note = (string?)null, WeightIncrementKg = (decimal?)20m },
            }, o => o.WithStrictOrdering());
        }
    }
}
