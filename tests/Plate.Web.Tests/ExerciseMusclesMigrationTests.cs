using FluentAssertions;
using Plate.Core.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Plate.Web.Tests;

/// <summary>The secondary muscles move from an array column to a table of their own, there and back, on a database of its own.</summary>
public class ExerciseMusclesMigrationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Secondary_muscles_move_to_their_own_table_and_back()
    {
        var connection = await fixture.NewDatabaseAsync("exercise_muscles_migration");
        await using var db = fixture.CreateContext(null, connection);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("SharedCatalogueEditing");
        // The numbers are what the array column held: the order of the enum. One has a muscle twice, which nothing prevented.
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO "Exercises" ("Id", "Name", "PrimaryMuscle", "SecondaryMuscles", "Equipment", "Category", "IsArchived") VALUES
                (1, 'Bench press', 'Chest', ARRAY[4, 2], 'Barbell', 'Strength', false),
                (2, 'Curl', 'Biceps', ARRAY[]::integer[], 'Barbell', 'Strength', false),
                (3, 'Everything', 'Chest', ARRAY[1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 10], 'Other', 'Strength', true);
            """);

        await db.Database.MigrateAsync();

        var exercises = await db.Exercises.OrderBy(e => e.Id).ToListAsync();
        exercises.Select(e => e.SecondaryMuscles).Should().BeEquivalentTo(new Muscle[][]
        {
            [Muscle.Shoulders, Muscle.Triceps],
            [],
            [.. Enum.GetValues<Muscle>().Where(m => m != Muscle.Chest)],
        }, o => o.WithStrictOrdering());

        await migrator.MigrateAsync("SharedCatalogueEditing");

        var arrays = await db.Database.SqlQueryRaw<string>("""SELECT array_to_string("SecondaryMuscles", ',') AS "Value" FROM "Exercises" ORDER BY "Id" """).ToListAsync();
        arrays.Should().Equal("2,4", "", "1,2,3,4,5,6,7,8,9,10");
    }
}
