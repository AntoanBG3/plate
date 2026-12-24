using System.Text.RegularExpressions;
using FluentAssertions;
using Plate.Core.Nutrition;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Plate.Web.Tests;

public class ServerTimingTests(PostgresFixture db) : IDisposable, IClassFixture<PostgresFixture>
{
    private readonly AppFactory app = new(db);

    public void Dispose() => app.Dispose();

    [Fact]
    public async Task Pages_report_app_and_database_time()
    {
        var (client, _) = await app.SignedInClientAsync();

        var response = await client.GetAsync("/today");

        var header = string.Join(",", response.Headers.GetValues("Server-Timing"));
        header.Should().MatchRegex(@"app;dur=\d+(\.\d+)?");
        Regex.Match(header, "db;dur=[0-9.]+;desc=\"(\\d+) queries\"").Success.Should().BeTrue(header);
    }

    [Fact]
    public async Task Today_page_stays_within_its_query_budget()
    {
        var (client, _) = await app.SignedInClientAsync();
        await client.GetAsync("/today"); // the first load may store the initial maintenance estimate

        var response = await client.GetAsync("/today");

        var header = string.Join(",", response.Headers.GetValues("Server-Timing"));
        var queries = int.Parse(Regex.Match(header, "desc=\"(\\d+) queries\"").Groups[1].Value);
        // 10 before the weekly summary (SPEC 6.5), which adds its stored-summary lookup and the AI settings read, one
        // for the programs that wait for an answer (SPEC 14.1), and two for the recommendation (SPEC 5.13): the food of the
        // last week and the workouts of the last four.
        queries.Should().BeLessThanOrEqualTo(15, header);
    }

    private const string Never = "600000";
    private const string Always = "0.001";

    private static AppFactory Limited(PostgresFixture db, LogCapture logs, string app, string database, string ai, Action<IServiceCollection>? services = null) =>
        new(db, settings: new Dictionary<string, string?> { ["SlowRequests:AppMs"] = app, ["SlowRequests:DbMs"] = database, ["SlowRequests:AiAppMs"] = ai },
            services: s =>
            {
                s.AddSingleton<ILoggerProvider>(logs);
                services?.Invoke(s);
            });

    [Fact]
    public async Task A_slow_request_is_logged_once_by_its_route_and_never_its_path_or_query()
    {
        var logs = new LogCapture();
        await using var slow = Limited(db, logs, Always, "0", Never);

        await slow.NewClient().GetAsync("/join/secret-token?q=secret-oats");

        var line = logs.Starting("Slow request").Should().ContainSingle().Subject;
        line.Level.Should().Be(LogLevel.Warning);
        line.Text.Should().MatchRegex(@"^Slow request: GET join/\{token\}, status \d{3}, app \d+ ms, db \d+ ms, \d+ queries, trace \w+").And.NotContain("secret");
    }

    [Fact]
    public async Task Slow_database_time_alone_is_enough()
    {
        var logs = new LogCapture();
        await using var slow = Limited(db, logs, Never, Always, Never);
        var (client, _) = await slow.SignedInClientAsync();

        await client.GetAsync("/today");

        logs.Starting("Slow request: GET today,").Should().ContainSingle().Which.Text.Should().MatchRegex(@", [1-9]\d* queries, ");
    }

    [Fact]
    public async Task Requests_under_the_limits_or_with_the_limits_off_are_not_logged()
    {
        foreach (var limit in new[] { Never, "0" })
        {
            var logs = new LogCapture();
            await using var quick = Limited(db, logs, limit, limit, limit);
            var (client, _) = await quick.SignedInClientAsync();

            await client.GetAsync("/today");

            logs.Starting("Slow request").Should().BeEmpty();
        }
    }

    [Fact]
    public async Task A_request_that_waits_for_AI_has_its_own_limit_and_a_failed_one_keeps_its_route()
    {
        foreach (var (ai, lines) in new[] { (Never, 0), (Always, 1) })
        {
            var logs = new LogCapture();
            await using var slow = Limited(db, logs, Never, "0", ai, s => s.AddScoped<IFoodParser, ThrowingParser>());
            var (client, _) = await slow.SignedInClientAsync();
            var token = await AppFactory.TokenAsync(client, "/food/add");

            await AppFactory.PostAsync(client, "/food/parse", token, new() { ["date"] = "2026-10-04", ["meal"] = "Lunch", ["text"] = "secret toast" });

            logs.Starting("Slow request").Should().HaveCount(lines);
            logs.Starting("Slow request: POST food/parse, status 500,").Should().HaveCount(lines);
        }
    }

    [Fact]
    public async Task Food_estimate_requests_use_the_AI_slow_request_limit()
    {
        foreach (var (ai, lines) in new[] { (Never, 0), (Always, 1) })
        {
            var logs = new LogCapture();
            await using var slow = Limited(db, logs, Always, "0", ai);
            var (client, _) = await slow.SignedInClientAsync();

            await client.GetAsync($"/food/review/{Guid.NewGuid()}/estimate?run=1");

            logs.Starting("Slow request: GET food/review/{id:guid}/estimate,").Should().HaveCount(lines);
        }
    }

    private sealed class ThrowingParser : IFoodParser
    {
        public Task<FoodParseResult> ParseAsync(string text, CancellationToken ct) => throw new InvalidOperationException("broken");
    }
}
