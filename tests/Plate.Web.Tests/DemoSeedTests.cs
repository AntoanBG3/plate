using FluentAssertions;
using Plate.Core.Domain;
using Plate.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Tests;

/// <summary>
/// tools/demo/seed.sql against the current schema. It names tables and columns itself, so without this a migration that
/// renames one would only be noticed when the demo doesn't start.
/// </summary>
public class DemoSeedTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task The_demo_data_loads_more_than_once_and_ends_today()
    {
        var user = Guid.NewGuid().ToString();
        await using var db = fixture.CreateContext(user);
        db.Users.Add(new AppUser { Id = user, UserName = "demo@plate.local", Email = "demo@plate.local", NormalizedUserName = "DEMO@PLATE.LOCAL", NormalizedEmail = "DEMO@PLATE.LOCAL" });
        db.Profiles.Add(new UserProfile { UserId = user, DisplayName = "Demo" });
        await db.SaveChangesAsync();
        var seed = await File.ReadAllTextAsync(Path.Combine(RepoPaths.Root, "tools", "demo", "seed.sql"));

        await db.Database.ExecuteSqlRawAsync(seed);
        await db.Database.ExecuteSqlRawAsync(seed);

        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Sofia")).DateTime);
        (await db.Sessions.CountAsync()).Should().Be(16);
        (await db.Bodyweights.CountAsync()).Should().Be(29);
        (await db.Bodyweights.MaxAsync(w => w.Date)).Should().Be(today);
        (await db.FoodLog.Select(f => f.Date).Distinct().CountAsync()).Should().Be(29);
        (await db.FoodLog.AnyAsync(f => f.Date == today)).Should().BeTrue();
        (await db.ExerciseSettings.SingleAsync(s => s.BarWeightKg != null)).WeightIncrementKg.Should().Be(5, "the leg press goes up in larger steps");
    }
}
