using System.Collections.Concurrent;
using System.Data.Common;
using System.Net;
using System.Security.Claims;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Plate.Core.Domain;
using Plate.Core.Summary;
using Plate.Web.Data;
using Plate.Web.Features.Counting;
using Plate.Web.Features.Diagnostics;

namespace Plate.Web.Tests;

public class StartupWarmUpTests(PostgresFixture db) : IClassFixture<PostgresFixture>
{
    private static readonly Regex WriteSql = new(@"\b(INSERT|UPDATE|DELETE|MERGE|TRUNCATE|CREATE|ALTER|DROP)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static async Task<PostgresFixture> ClonedDatabaseAsync()
    {
        var clone = new PostgresFixture();
        await clone.InitializeAsync();
        return clone;
    }

    [Fact]
    public async Task Warm_up_renders_every_page_as_200_with_zero_database_writes_and_no_noise()
    {
        var clone = await ClonedDatabaseAsync();
        try
        {
            var logs = new LogCapture();
            SqlCaptureInterceptor? sql = null;

            await using var app = new AppFactory(
                clone,
                settings: new Dictionary<string, string?>
                {
                    ["Startup:WarmUp"] = "true",
                    // Strictest possible thresholds so any leaked slow-request warning fails the test.
                    ["SlowRequests:AppMs"] = "0.001",
                    ["SlowRequests:DbMs"] = "0.001",
                },
                services: s =>
                {
                    s.AddSingleton<ILoggerProvider>(logs);
                    s.AddSingleton(sp => sql = new SqlCaptureInterceptor(sp.GetRequiredService<IHttpContextAccessor>()));
                    s.AddDbContext<AppDbContext>((sp, o) => o
                        .UseNpgsql(clone.ConnectionString)
                        .AddInterceptors(sp.GetRequiredService<DbTimingInterceptor>(), sp.GetRequiredService<SqlCaptureInterceptor>()));
                });

            // Accessing Services starts the TestServer host and triggers ApplicationStarted.
            var warmUp = app.Services.GetRequiredService<StartupWarmUp>();
            warmUp.Enabled.Should().BeTrue();
            var summary = await warmUp.WaitAsync(CancellationToken.None);

            summary.Ran.Should().BeTrue();
            summary.Results.Select(r => r.Path).Should().Equal(StartupWarmUp.Paths);
            foreach (var result in summary.Results)
            {
                result.StatusCode.Should().Be(200, $"{result.Path} should render HTTP 200 during warm-up");
                result.Bytes.Should().BeGreaterThan(1000, $"{result.Path} should render an HTML page");
                result.Error.Should().BeNull(result.Path);
            }

            // Warm-up must execute real read queries against Postgres and zero write statements.
            sql.Should().NotBeNull();
            sql!.WarmUpCommands.Should().NotBeEmpty();
            sql.WarmUpCommands.Where(cmd => WriteSql.IsMatch(cmd)).Should().BeEmpty("warm-up must be strictly read-only");

            await app.Services.GetRequiredService<DailyTotals>().FlushAsync(CancellationToken.None);
            await using (var verify = clone.CreateContext(null))
            {
                (await verify.Users.IgnoreQueryFilters().CountAsync()).Should().Be(0);
                (await verify.Profiles.IgnoreQueryFilters().CountAsync()).Should().Be(0);
                (await verify.FoodLog.IgnoreQueryFilters().CountAsync()).Should().Be(0);
                (await verify.NutritionTargetDays.IgnoreQueryFilters().CountAsync()).Should().Be(0);
                (await verify.MaintenanceEstimates.IgnoreQueryFilters().CountAsync()).Should().Be(0);
                (await verify.WeeklySummaries.IgnoreQueryFilters().CountAsync()).Should().Be(0);
                (await verify.Sessions.IgnoreQueryFilters().CountAsync()).Should().Be(0);
                (await verify.Templates.IgnoreQueryFilters().CountAsync()).Should().Be(0);
                (await verify.Bodyweights.IgnoreQueryFilters().CountAsync()).Should().Be(0);
                (await verify.Feedback.IgnoreQueryFilters().CountAsync()).Should().Be(0);
                (await verify.ParseRuns.IgnoreQueryFilters().CountAsync()).Should().Be(0);
                (await verify.OnboardingChats.IgnoreQueryFilters().CountAsync()).Should().Be(0);
                (await verify.SavedMeals.IgnoreQueryFilters().CountAsync()).Should().Be(0);
                (await verify.UsualFoods.IgnoreQueryFilters().CountAsync()).Should().Be(0);
                (await verify.AiCalls.IgnoreQueryFilters().CountAsync()).Should().Be(0);
                (await verify.ErrorEvents.CountAsync()).Should().Be(0);
                (await verify.ErrorEventDays.CountAsync()).Should().Be(0);
                (await verify.DailyTotals.CountAsync()).Should().Be(0);
                (await verify.AdminAudit.CountAsync()).Should().Be(0);
            }

            var line = logs.Starting($"Startup warm-up: {StartupWarmUp.Paths.Count}/{StartupWarmUp.Paths.Count} pages warmed in ")
                .Should().ContainSingle().Subject;
            line.Level.Should().Be(LogLevel.Information);
            logs.Starting("Slow request").Should().BeEmpty();
            logs.Lines.Where(l => l.Level >= LogLevel.Error).Should().BeEmpty();
        }
        finally
        {
            await clone.DisposeAsync();
        }
    }

    [Fact]
    public async Task Warm_up_is_skipped_when_disabled()
    {
        var logs = new LogCapture();
        await using var app = new AppFactory(db, services: s => s.AddSingleton<ILoggerProvider>(logs));

        var warmUp = app.Services.GetRequiredService<StartupWarmUp>();
        var summary = await warmUp.WaitAsync(CancellationToken.None);

        warmUp.Enabled.Should().BeFalse();
        summary.Ran.Should().BeFalse();
        summary.Results.Should().BeEmpty();
        logs.Starting("Startup warm-up").Should().BeEmpty();
    }

    [Fact]
    public async Task External_requests_never_trigger_the_warm_up_profile_bypass()
    {
        var clone = await ClonedDatabaseAsync();
        try
        {
            await using var app = new AppFactory(
                clone,
                settings: new Dictionary<string, string?>
                {
                    ["Startup:WarmUp"] = "true",
                });

            await app.Services.GetRequiredService<StartupWarmUp>().WaitAsync(CancellationToken.None);

            var client = app.NewClient();

            // 1. Unauthenticated request redirects to login.
            var anonymous = await client.GetAsync("/today");
            AppFactory.IsRedirectTo(anonymous, "https://localhost/account/login").Should().BeTrue();

            // 2. Bogus cookie value redirects to login.
            var cookieOpts = app.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(IdentityConstants.ApplicationScheme);
            var bogus = new HttpRequestMessage(HttpMethod.Get, "/today");
            bogus.Headers.Add("Cookie", $"{cookieOpts.Cookie.Name}={StartupWarmUp.UserId}");
            AppFactory.IsRedirectTo(await client.SendAsync(bogus), "https://localhost/account/login").Should().BeTrue();

            // 3. Even a cryptographically valid auth cookie for the sentinel user id lacks the in-process HttpContext.Items marker.
            var now = DateTimeOffset.UtcNow;
            var ticket = new AuthenticationTicket(
                new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim(ClaimTypes.NameIdentifier, StartupWarmUp.UserId), new Claim(ClaimTypes.Name, StartupWarmUp.UserId)],
                    IdentityConstants.ApplicationScheme)),
                new AuthenticationProperties { IssuedUtc = now, ExpiresUtc = now.AddMinutes(5) },
                IdentityConstants.ApplicationScheme);
            var forgedCookie = $"{cookieOpts.Cookie.Name}={cookieOpts.TicketDataFormat.Protect(ticket)}";

            var forgedNoRow = new HttpRequestMessage(HttpMethod.Get, "/today");
            forgedNoRow.Headers.Add("Cookie", forgedCookie);
            var noRowResponse = await client.SendAsync(forgedNoRow);
            noRowResponse.StatusCode.Should().NotBe(HttpStatusCode.OK, "an external request must never receive the synthetic warm-up profile");

            // 4. Even if an un-onboarded account existed with the sentinel user id, external HTTP requests still hit onboarding redirect.
            await using (var seed = clone.CreateContext(null))
            {
                seed.Users.Add(new AppUser { Id = StartupWarmUp.UserId, UserName = "warmup@test.local", NormalizedUserName = "WARMUP@TEST.LOCAL", Email = "warmup@test.local", NormalizedEmail = "WARMUP@TEST.LOCAL" });
                seed.Profiles.Add(new UserProfile { UserId = StartupWarmUp.UserId, DisplayName = "Real", OnboardedAt = null });
                await seed.SaveChangesAsync();
            }

            var forgedUnonboarded = new HttpRequestMessage(HttpMethod.Get, "/today");
            forgedUnonboarded.Headers.Add("Cookie", forgedCookie);
            var unonboardedResponse = await client.SendAsync(forgedUnonboarded);
            AppFactory.IsRedirectTo(unonboardedResponse, "/welcome").Should().BeTrue("the sentinel id alone must never bypass onboarding");
        }
        finally
        {
            await clone.DisposeAsync();
        }
    }

    [Fact]
    public async Task Warm_up_catches_route_exceptions_without_crashing_or_recording_errors()
    {
        var clone = await ClonedDatabaseAsync();
        try
        {
            var logs = new LogCapture();

            await using var app = new AppFactory(
                clone,
                settings: new Dictionary<string, string?>
                {
                    ["Startup:WarmUp"] = "true",
                },
                services: s =>
                {
                    s.AddSingleton<ILoggerProvider>(logs);
                    s.AddScoped<IWeeklySummaryWriter, ThrowingWeeklySummaryWriter>();
                });

            var warmUp = app.Services.GetRequiredService<StartupWarmUp>();
            var summary = await warmUp.WaitAsync(CancellationToken.None);

            summary.Ran.Should().BeTrue();
            var today = summary.Results.Single(r => r.Path == "/today");
            today.StatusCode.Should().Be(500);
            today.Error.Should().Be(nameof(InvalidOperationException));

            // The failure on /today must not stop the rest of the routes or crash the host.
            summary.Results.Where(r => r.Path != "/today").Should().OnlyContain(r => r.StatusCode == 200);
            (await app.NewClient().GetStringAsync("/health")).Should().Be("ok");

            logs.Starting("Startup warm-up route /today failed").Should().ContainSingle().Which.Level.Should().Be(LogLevel.Warning);
            logs.Starting($"Startup warm-up: {StartupWarmUp.Paths.Count - 1}/{StartupWarmUp.Paths.Count} pages returned 200")
                .Should().ContainSingle().Which.Level.Should().Be(LogLevel.Warning);
            logs.Lines.Where(l => l.Level >= LogLevel.Error).Should().BeEmpty("warm-up failures must log a warning, never an unhandled error");

            await app.Services.GetRequiredService<DailyTotals>().FlushAsync(CancellationToken.None);
            await using var verify = clone.CreateContext(null);
            (await verify.ErrorEvents.CountAsync()).Should().Be(0);
            (await verify.ErrorEventDays.CountAsync()).Should().Be(0);
            (await verify.DailyTotals.CountAsync()).Should().Be(0);
        }
        finally
        {
            await clone.DisposeAsync();
        }
    }

    private sealed class SqlCaptureInterceptor(IHttpContextAccessor accessor) : DbCommandInterceptor
    {
        private readonly ConcurrentQueue<string> warmUpCommands = new();

        public IReadOnlyList<string> WarmUpCommands => warmUpCommands.ToArray();

        private void Record(DbCommand command)
        {
            if (StartupWarmUp.IsWarmUpRequest(accessor.HttpContext))
            {
                warmUpCommands.Enqueue(command.CommandText);
            }
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Record(command);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Record(command);
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
        {
            Record(command);
            return result;
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
        {
            Record(command);
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
        {
            Record(command);
            return result;
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Record(command);
            return ValueTask.FromResult(result);
        }
    }

    private sealed class ThrowingWeeklySummaryWriter : IWeeklySummaryWriter
    {
        public Task<bool> IsAvailableAsync(CancellationToken ct) => throw new InvalidOperationException("simulated failure");

        public Task<WeeklySummaryResult> WriteAsync(WeekFacts facts, bool bulgarian, CancellationToken ct) =>
            throw new InvalidOperationException("simulated failure");
    }
}
