using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Plate.Core.Domain;
using Plate.Web.Data;

namespace Plate.Web.Tests;

public class FeatureMigrationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task All_eight_existing_choices_survive_both_directions()
    {
        await using var db = fixture.CreateContext(null, await fixture.CopyDatabaseAsync());
        foreach (var mask in Enumerable.Range(0, 8))
        {
            db.Users.Add(new AppUser { Id = mask.ToString(), UserName = $"tester{mask}" });
            db.Profiles.Add(new UserProfile { UserId = mask.ToString(), HiddenFeatures = (HiddenFeatures)mask });
        }
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        await db.GetService<IMigrator>().MigrateAsync("ExerciseLoads");
        var old = await db.Database.SqlQueryRaw<int>("""
            SELECT (NOT "ShowWorkoutsOnToday")::int + 2 * (NOT "TrackRpe")::int + 4 * (NOT "WeeklySummaryEnabled")::int AS "Value"
            FROM "Profiles" ORDER BY "UserId"
            """).ToListAsync();
        old.Should().Equal(Enumerable.Range(0, 8));
        await db.Database.MigrateAsync();
        (await db.Profiles.IgnoreQueryFilters().OrderBy(p => p.UserId).Select(p => (int)p.HiddenFeatures).ToListAsync()).Should().Equal(old);
    }
}
