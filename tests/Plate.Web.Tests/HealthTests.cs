using System.Net;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Plate.Web.Tests;

/// <summary>GET /health says whether the database answers, to anyone, and nothing else (SPEC 10).</summary>
public class HealthTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task It_answers_ok_without_signing_in()
    {
        await using var app = new AppFactory(fixture);

        var response = await app.NewClient().GetAsync("/health");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Be("ok");
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        response.Headers.Should().NotContainKey("Set-Cookie");
    }

    [Fact]
    public async Task A_database_that_does_not_answer_is_503_and_logged_and_the_answer_says_no_more()
    {
        // A database of its own, dropped while the app runs.
        var connection = await fixture.CopyDatabaseAsync();
        var logs = new LogCapture();
        await using var app = new AppFactory(fixture,
            settings: new Dictionary<string, string?> { ["ConnectionStrings:Default"] = connection, ["Startup:PrepareData"] = "false" },
            services: s => s.AddSingleton<ILoggerProvider>(logs));
        var client = app.NewClient();
        (await client.GetAsync("/health")).StatusCode.Should().Be(HttpStatusCode.OK);
        await using (var admin = new NpgsqlConnection(fixture.ConnectionString))
        {
            await admin.OpenAsync();
            await using var drop = new NpgsqlCommand($"DROP DATABASE {new NpgsqlConnectionStringBuilder(connection).Database} WITH (FORCE)", admin);
            await drop.ExecuteNonQueryAsync();
        }

        var response = await client.GetAsync("/health");

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await response.Content.ReadAsStringAsync()).Should().Be("unavailable");
        logs.Starting("Health check failed").Should().ContainSingle().Which.Level.Should().Be(LogLevel.Error);
    }

    [Fact]
    public async Task It_is_rate_limited()
    {
        await using var app = new AppFactory(fixture, settings: new Dictionary<string, string?> { ["RateLimits:HealthPerWindow"] = "2" });
        var client = app.NewClient();

        (await client.GetAsync("/health")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.GetAsync("/health")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.GetAsync("/health")).StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
    }
}
