using FluentAssertions;
using Plate.Core.Domain;
using Plate.Web.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Plate.Web.Tests;

/// <summary>What the goal-change and category columns hold for the rows that were there before them, on a database of its own.</summary>
public class PlanMigrationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Goals_without_a_known_start_count_from_the_update_and_recipes_become_dishes()
    {
        var connection = await fixture.NewDatabaseAsync("plan_migration");
        await using (var db = fixture.CreateContext(null, connection))
        {
            await db.GetService<IMigrator>().MigrateAsync("AddWaist");
            foreach (var (id, goal) in new[] { ("a", Goal.Cut), ("b", Goal.Maintain), ("c", Goal.Bulk) })
            {
                db.Users.Add(new AppUser { Id = id, UserName = $"{id}@test", Email = $"{id}@test", NormalizedUserName = $"{id}@TEST", NormalizedEmail = $"{id}@TEST" });
                await db.SaveChangesAsync();
                await InsertAsync(db, "Profiles", new() { ["UserId"] = id, ["Goal"] = goal.ToString() });
            }

            await InsertAsync(db, "FoodItems", new() { ["Name"] = "Soup", ["Source"] = "Recipe" });
            await InsertAsync(db, "FoodItems", new() { ["Name"] = "Wafer", ["Source"] = "OpenFoodFacts" });
        }

        await using (var db = fixture.CreateContext(null, connection))
        {
            await db.Database.MigrateAsync();

            var changed = await db.Profiles.IgnoreQueryFilters().ToDictionaryAsync(p => p.UserId, p => p.GoalChangedOn);
            changed["a"].Should().BeNull("a cut has its own start date");
            changed["b"].Should().NotBeNull();
            changed["c"].Should().NotBeNull();
            var categories = await db.FoodItems.IgnoreQueryFilters().ToDictionaryAsync(f => f.Name, f => f.Category);
            categories.Should().BeEquivalentTo(new Dictionary<string, FoodCategory?> { ["Soup"] = FoodCategory.Dishes, ["Wafer"] = null });
        }
    }

    /// <summary>A row in the table as it was then: the columns not given that must have a value get a zero of their type.</summary>
    private static async Task InsertAsync(AppDbContext db, string table, Dictionary<string, string> values)
    {
        var required = await db.Database.SqlQuery<string>($"""
            SELECT column_name || ' ' || data_type AS "Value" FROM information_schema.columns
            WHERE table_schema = 'public' AND table_name = {table} AND is_nullable = 'NO' AND column_default IS NULL AND is_identity = 'NO' AND is_generated = 'NEVER'
            """).ToListAsync();
        var columns = values.ToDictionary(v => v.Key, v => $"'{v.Value}'");
        foreach (var (name, type) in required.Select(c => (c[..c.IndexOf(' ')], c[(c.IndexOf(' ') + 1)..])))
        {
            columns.TryAdd(name, type switch
            {
                "boolean" => "false",
                "character varying" or "text" => "''",
                "uuid" => "gen_random_uuid()",
                "date" or "timestamp with time zone" => "now()",
                "jsonb" => "'{}'",
                _ => "0",
            });
        }

#pragma warning disable EF1002 // the names and values are this file's own
        await db.Database.ExecuteSqlRawAsync($"INSERT INTO \"{table}\" ({string.Join(", ", columns.Keys.Select(k => $"\"{k}\""))}) VALUES ({string.Join(", ", columns.Values).Replace("{", "{{").Replace("}", "}}")})");
#pragma warning restore EF1002
    }
}
