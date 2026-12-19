using FluentAssertions;
using Plate.Core.Domain;
using Plate.Web.Data.Seed;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Plate.Web.Tests;

/// <summary>What the app does to its database at startup is logged with its time and rows changed (SPEC 10).</summary>
public class StartupDataTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Migrations_seeds_and_fixups_are_logged_with_their_counts()
    {
        var connection = await fixture.NewDatabaseAsync($"startup_{Guid.NewGuid():N}");
        var migrations = fixture.CreateContext(null, connection).Database.GetMigrations().ToList();

        var first = await PrepareAsync(connection);
        first.Starting("Startup migrations: ").Should().ContainSingle().Which.Text
            .Should().MatchRegex($@"^Startup migrations: {migrations.Count} applied in \d+ ms \(").And.Contain(migrations[^1]);
        first.Starting("Startup seeds: checked in ").Should().ContainSingle();

        await using (var db = fixture.CreateContext(null, connection))
        {
            db.FoodItems.Add(new FoodItem { Name = "Картофен чипc secret", Source = FoodSource.Reference, KcalPer100g = 500, ProteinPer100g = 5, CarbsPer100g = 50, FatPer100g = 30 });
            await db.SaveChangesAsync();
        }

        var second = await PrepareAsync(connection);
        second.Starting("Startup migrations: ").Should().ContainSingle().Which.Text.Should().MatchRegex(@"^Startup migrations: 0 applied in \d+ ms \(none pending\)$");
        var fixups = second.Starting("Startup fixups: ").Should().ContainSingle().Subject;
        fixups.Text.Should().MatchRegex(@"^Startup fixups: 1 rows changed in \d+ ms \(.*mixed-script names 1,").And.NotContain("secret");
        fixups.Level.Should().Be(LogLevel.Information);
    }

    private async Task<LogCapture> PrepareAsync(string connection)
    {
        var logs = new LogCapture();
        await using var db = fixture.CreateContext(null, connection);
        await StartupData.PrepareAsync(db, new ConfigurationBuilder().Build(), AppContext.BaseDirectory, logs.CreateLogger("app"), default);
        return logs;
    }

    [Fact]
    public async Task A_step_that_fails_is_logged_without_the_database_message_and_still_stops_the_start()
    {
        var logs = new LogCapture();
        await using var db = fixture.CreateContext(null);

        var run = () => StartupData.StepAsync("fixups", logs.CreateLogger("app"),
            () => db.Database.ExecuteSqlRawAsync("SELECT 'secret name'::integer"));

        await run.Should().ThrowAsync<Npgsql.PostgresException>();
        var line = logs.Lines.Should().ContainSingle().Subject;
        line.Level.Should().Be(LogLevel.Error);
        line.Text.Should().MatchRegex(@"^Startup fixups failed after \d+ ms: PostgresException, SQLSTATE 22P02$");
        line.Exception.Should().BeNull("its message quotes the value");
    }

    [Fact]
    public async Task A_database_that_cannot_be_reached_is_logged_at_startup()
    {
        var logs = new LogCapture();
        await using var db = fixture.CreateContext(null, "Host=127.0.0.1;Port=9;Username=x;Password=secret;Timeout=2");

        var run = () => StartupData.PrepareAsync(db, new ConfigurationBuilder().Build(), AppContext.BaseDirectory, logs.CreateLogger("app"), default);

        await run.Should().ThrowAsync<Exception>();
        logs.Lines.Should().ContainSingle().Which.Text.Should().StartWith("Startup migration check failed after ").And.NotContain("secret");
    }
}
