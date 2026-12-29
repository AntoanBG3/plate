using System.Net;
using System.Text.Json;
using FluentAssertions;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Core.Speech;
using Plate.Web.Cli;
using Plate.Web.Data;
using Plate.Web.Features.Counting;
using Plate.Web.Features.Feedback;
using Plate.Web.Features.Undo;
using Plate.Web.Integrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Plate.Web.Tests;

/// <summary>Anonymous totals per UTC day: they add up, can be turned off, and hold nothing about anyone (SPEC 11).</summary>
public class DailyTotalsTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static int nextDay;

    /// <summary>A clock on a day no other test writes to. In the future, so the purge at startup leaves it alone.</summary>
    private sealed class OwnDay : TimeProvider
    {
        private readonly DateTimeOffset now = new DateTimeOffset(2100, 1, 1, 23, 30, 0, TimeSpan.Zero).AddDays(Interlocked.Increment(ref nextDay));

        public DateOnly Day => DateOnly.FromDateTime(now.UtcDateTime);

        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class Scopes(PostgresFixture fixture) : IServiceScopeFactory, IServiceScope, IServiceProvider
    {
        public string? Connection { get; set; }

        public IServiceScope CreateScope() => new Scopes(fixture) { Connection = Connection };

        public IServiceProvider ServiceProvider => this;

        private AppDbContext? db;

        public object? GetService(Type type) => type == typeof(AppDbContext) ? db ??= fixture.CreateContext(null, Connection) : null;

        public void Dispose() => db?.Dispose();
    }

    private static DailyTotals Totals(IServiceScopeFactory scopes, TimeProvider time, bool enabled = true, ILogger<DailyTotals>? log = null) =>
        new(scopes, time, Options.Create(new DailyTotalsOptions { Enabled = enabled }), log ?? NullLogger<DailyTotals>.Instance);

    private async Task<List<DailyTotal>> StoredAsync(DateOnly day)
    {
        await using var db = fixture.CreateContext(null);
        return await db.DailyTotals.AsNoTracking().Where(t => t.Day == day).ToListAsync();
    }

    [Fact]
    public async Task Counts_made_and_saved_at_the_same_time_add_up()
    {
        var clock = new OwnDay();
        // Two, as the app and a CLI command run at once, each saving while it counts.
        var processes = new[] { Totals(new Scopes(fixture), clock), Totals(new Scopes(fixture), clock) };

        await Task.WhenAll(processes.SelectMany(totals => Enumerable.Range(0, 10).Select(_ => Task.Run(async () =>
        {
            for (var i = 0; i < 25; i++)
            {
                totals.CountFeature(FoodFeatures.Text);
                totals.CountAi("parser", failed: i % 5 == 0, TimeSpan.FromMilliseconds(10), 0.0001m);
                totals.CountCall("openrouter", failed: i % 5 == 0, TimeSpan.FromMilliseconds(10));
                if (i % 5 == 0)
                {
                    await totals.FlushAsync(default);
                }
            }

            await totals.FlushAsync(default);
        }))));

        var stored = await StoredAsync(clock.Day);
        stored.Should().HaveCount(3);
        stored.Single(t => t.Kind == TotalKind.Feature).Should().BeEquivalentTo(new { Name = "food.text", Count = 500L, Failures = 0L, DurationMs = 0L, Cost = 0m });
        stored.Single(t => t.Kind == TotalKind.Ai).Should().BeEquivalentTo(new { Name = "parser", Count = 500L, Failures = 100L, DurationMs = 5000L, Cost = 0.05m });
        stored.Single(t => t.Kind == TotalKind.External).Should().BeEquivalentTo(new { Name = "openrouter", Count = 500L, Failures = 100L, DurationMs = 5000L });
    }

    [Fact]
    public async Task A_save_that_fails_is_logged_without_throwing_and_keeps_the_counts()
    {
        var clock = new OwnDay();
        var logs = new LogCapture();
        var scopes = new Scopes(fixture) { Connection = "Host=127.0.0.1;Port=9;Username=x;Password=x;Timeout=2" };
        var totals = Totals(scopes, clock, log: logs.Factory().CreateLogger<DailyTotals>());
        totals.CountFeature(FoodFeatures.Barcode);

        await totals.FlushAsync(default);
        logs.Starting("Daily totals couldn't be saved").Should().ContainSingle().Which.Level.Should().Be(LogLevel.Warning);

        totals.CountFeature(FoodFeatures.Barcode);
        scopes.Connection = null;
        await totals.FlushAsync(default);
        (await StoredAsync(clock.Day)).Should().ContainSingle().Which.Count.Should().Be(2);
    }

    [Fact]
    public async Task Nothing_is_counted_while_they_are_off()
    {
        var clock = new OwnDay();
        var totals = Totals(new Scopes(fixture), clock, enabled: false);

        totals.CountFeature(FoodFeatures.Text);
        totals.CountError(ErrorOrigin.Server, "X");
        totals.CountCall("openrouter", false, TimeSpan.Zero);
        totals.CountAi("parser", false, TimeSpan.Zero, 1);
        await totals.FlushAsync(default);

        (await StoredAsync(clock.Day)).Should().BeEmpty();
    }

    [Fact]
    public async Task The_server_setting_turns_them_off()
    {
        await using var off = new AppFactory(fixture, settings: new Dictionary<string, string?> { ["DailyTotals:Enabled"] = "false" });
        off.Services.GetRequiredService<DailyTotals>().Enabled.Should().BeFalse();
        await using var on = new AppFactory(fixture);
        on.Services.GetRequiredService<DailyTotals>().Enabled.Should().BeTrue("they are on unless turned off");
    }

    /// <summary>What was added to today's totals of one kind while <paramref name="work"/> ran.</summary>
    private async Task<Dictionary<string, long>> AddedAsync(AppFactory app, TotalKind kind, Func<Task> work)
    {
        async Task<Dictionary<string, long>> NowAsync()
        {
            await app.Services.GetRequiredService<DailyTotals>().FlushAsync(default);
            await using var db = fixture.CreateContext(null);
            // All days: the test may run over midnight.
            return await db.DailyTotals.Where(t => t.Kind == kind).GroupBy(t => t.Name).ToDictionaryAsync(g => g.Key, g => g.Sum(t => t.Count));
        }

        var before = await NowAsync();
        await work();
        return (await NowAsync()).Select(t => (t.Key, Added: t.Value - before.GetValueOrDefault(t.Key))).Where(t => t.Added != 0)
            .ToDictionary(t => t.Key, t => t.Added);
    }

    [Fact]
    public async Task Each_way_of_logging_food_is_counted_once_under_its_own_name()
    {
        var transcriber = new FakeTranscriber();
        await using var app = new AppFactory(fixture, services: s => s.AddScoped<ISpeechTranscriber>(_ => transcriber));
        var (client, userId) = await app.SignedInUserAsync();
        var token = await AppFactory.TokenAsync(client, "/food");
        await using var db = fixture.CreateContext(null);
        var foodId = await db.FoodItems.Where(f => f.OwnerUserId == null).Select(f => f.Id).FirstAsync();

        Task<Dictionary<string, long>> PostAsync(string path, params (string Name, string Value)[] more) => AddedAsync(app, TotalKind.Feature, async () =>
        {
            var fields = new Dictionary<string, string>
            {
                ["date"] = "2026-10-05", ["meal"] = "Dinner", ["description"] = "secret soup", ["grams"] = "100",
                ["kcal"] = "100", ["protein"] = "10", ["carbs"] = "10", ["fat"] = "2", ["foodItemId"] = foodId.ToString(),
            };
            foreach (var (name, value) in more)
            {
                fields[name] = value;
            }

            (await AppFactory.PostAsync(client, path, token, fields)).StatusCode.Should().Be(HttpStatusCode.Redirect, path);
        });
        static Dictionary<string, long> Once(string name) => new() { [name] = 1 };

        (string, string)[] Row(int i) => [($"items[{i}].Include", "true"), ($"items[{i}].Description", "secret soup"), ($"items[{i}].Grams", "100"),
            ($"items[{i}].Kcal", "100"), ($"items[{i}].Protein", "10"), ($"items[{i}].Carbs", "10"), ($"items[{i}].Fat", "2")];
        (await PostAsync("/food/confirm", [.. Row(0), .. Row(1)])).Should().BeEquivalentTo(Once("food.text"), "two foods saved together are one use");
        (await PostAsync("/food/log-item", ("source", "Barcode"))).Should().BeEquivalentTo(Once("food.barcode"));
        (await PostAsync("/food/log-item", ("source", "Search"))).Should().BeEquivalentTo(Once("food.search"));
        (await PostAsync("/food/log-recent")).Should().BeEquivalentTo(Once("food.recent"));
        (await PostAsync("/food/quick")).Should().BeEquivalentTo(Once("food.quick"));
        (await PostAsync("/food/items", ("name", "secret stew"))).Should().BeEquivalentTo(Once("food.manual"));

        var scan = new LabelScan { UserId = userId, CreatedAt = DateTimeOffset.UtcNow };
        db.LabelScans.Add(scan);
        await db.SaveChangesAsync();
        (await PostAsync("/food/items", ("name", "secret bar"), ("labelScanId", scan.Id.ToString()))).Should().BeEquivalentTo(Once("food.label"));

        (await AddedAsync(app, TotalKind.Feature, async () =>
        {
            var form = new MultipartFormDataContent { { new ByteArrayContent(DictationTests.Wav(1)), "audio", "dictation.wav" } };
            var request = new HttpRequestMessage(HttpMethod.Post, "/food/transcribe") { Content = form };
            request.Headers.Add("RequestVerificationToken", token);
            (await client.SendAsync(request)).StatusCode.Should().Be(HttpStatusCode.OK);
        })).Should().BeEquivalentTo(Once("food.voice"));

        (await db.DailyTotals.Select(t => t.Name).ToListAsync()).Should().NotContain(n => n.Contains("secret"));
    }

    [Fact]
    public async Task Errors_are_counted_by_type_and_a_browsers_own_words_are_not_kept()
    {
        await using var app = new AppFactory(fixture);
        var recorder = app.Services.GetRequiredService<ErrorRecorder>();
        ErrorReport Report(ErrorOrigin origin, string type, string message) => new(origin, type, message, null, "/food", null, null, null);

        var added = await AddedAsync(app, TotalKind.Error, async () =>
        {
            await recorder.RecordAsync(Report(ErrorOrigin.Server, "TimeoutException", "secret soup"), default);
            await recorder.RecordAsync(Report(ErrorOrigin.Client, "TypeError", "secret soup"), default);
            await recorder.RecordAsync(Report(ErrorOrigin.Client, "SecretSoupError", "x"), default);
            await recorder.RecordAsync(Report(ErrorOrigin.Client, "Error", "Transition was aborted because of invalid state"), default);
        });

        added.Should().BeEquivalentTo(new Dictionary<string, long> { ["server.TimeoutException"] = 1, ["client.TypeError"] = 1, ["client.other"] = 1 });
    }

    private sealed class Answer(Func<HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(answer());
    }

    [Fact]
    public async Task Calls_to_outside_services_are_counted_with_their_failures()
    {
        async Task<(long Count, long Failures)> CallsAsync(string provider, params Func<HttpResponseMessage>[] answers)
        {
            var clock = new OwnDay();
            var totals = Totals(new Scopes(fixture), clock);
            foreach (var answer in answers)
            {
                using var client = new HttpClient(new ExternalCallCounter(provider, totals, TimeProvider.System) { InnerHandler = new Answer(answer) });
                try
                {
                    await client.GetAsync("http://service.test/secret?q=secret");
                }
                catch (HttpRequestException)
                {
                    // Counted as a failure, and still thrown.
                }
            }

            await totals.FlushAsync(default);
            var total = (await StoredAsync(clock.Day)).Should().ContainSingle().Subject;
            (total.Kind, total.Name).Should().Be((TotalKind.External, provider));
            return (total.Count, total.Failures);
        }

        static Func<HttpResponseMessage> Status(HttpStatusCode status) => () => new HttpResponseMessage(status) { Content = new StringContent("{}") };
        Func<HttpResponseMessage> dropped = () => throw new HttpRequestException("secret");

        (await CallsAsync("openrouter", Status(HttpStatusCode.OK), Status(HttpStatusCode.NotFound), Status(HttpStatusCode.BadGateway), dropped)).Should().Be((4, 3));
        (await CallsAsync("openfoodfacts", Status(HttpStatusCode.OK), Status(HttpStatusCode.NotFound), Status(HttpStatusCode.TooManyRequests))).Should().Be((3, 1),
            "a product it doesn't have is an answer");
        (await CallsAsync("push", Status(HttpStatusCode.Created), Status(HttpStatusCode.Gone), Status(HttpStatusCode.NotFound), Status(HttpStatusCode.Forbidden))).Should().Be((4, 1),
            "a browser that is gone is an answer");
    }

    [Fact]
    public async Task The_apps_own_clients_count_their_calls()
    {
        await using var app = new AppFactory(fixture,
            settings: new Dictionary<string, string?> { ["OpenRouter:ApiKey"] = "sk-or-v1-test-0123456789abcdef", ["OpenRouter:Model"] = "openai/gpt-x" },
            services: s => s.AddHttpClient<IFoodDatabase, OpenFoodFactsClient>().ConfigurePrimaryHttpMessageHandler(() => new Answer(() => new HttpResponseMessage(HttpStatusCode.NotFound))));

        var added = await AddedAsync(app, TotalKind.External, async () =>
        {
            using var scope = app.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IFoodDatabase>().GetByBarcodeAsync("3800123456789", default);
            await scope.ServiceProvider.GetRequiredService<IFoodParser>().ParseAsync("secret soup", default);
        });

        added.Should().ContainKey("openfoodfacts").WhoseValue.Should().Be(1);
        added.Should().ContainKey("openrouter").WhoseValue.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task AI_cost_is_counted_without_a_signed_in_user()
    {
        var clock = new OwnDay();
        var totals = Totals(new Scopes(fixture), clock);
        using var client = new HttpClient(new AiUsageRecorder("parser", new FixedCurrentUser(null), new Scopes(fixture), clock, totals, NullLogger<AiUsageRecorder>.Instance)
        {
            InnerHandler = new Answer(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"usage":{"cost":0.0004211}}""") }),
        });

        await client.PostAsync("http://openrouter.test/api/v1/chat/completions", new StringContent("""{"model":"x","text":"secret soup"}"""));
        await client.PostAsync("http://openrouter.test/api/v1/chat/completions", new StringContent("""{"model":"x","text":"secret soup"}"""));
        await totals.FlushAsync(default);

        var total = (await StoredAsync(clock.Day)).Should().ContainSingle().Subject;
        (total.Kind, total.Name, total.Count, total.Failures, total.Cost).Should().Be((TotalKind.Ai, "parser", 2, 0, 0.0008422m));
    }

    [Fact]
    public async Task Totals_older_than_400_days_are_removed()
    {
        var now = DateTimeOffset.UtcNow;
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        await using var db = fixture.CreateContext(null);
        db.DailyTotals.AddRange(
            new DailyTotal { Day = today.AddDays(-401), Kind = TotalKind.Feature, Name = "purge", Count = 1 },
            new DailyTotal { Day = today.AddDays(-400), Kind = TotalKind.Feature, Name = "purge", Count = 1 });
        await db.SaveChangesAsync();

        await SoftDeletePurge.PurgeFeedbackAsync(db, now, default);

        (await db.DailyTotals.Where(t => t.Name == "purge").Select(t => t.Day).ToListAsync()).Should().Equal(today.AddDays(-400));
    }

    [Fact]
    public async Task The_admin_command_shows_the_last_days_newest_first()
    {
        // A database of its own, so the output is only what is added here.
        var connection = await fixture.CopyDatabaseAsync();
        await using var app = new AppFactory(fixture, settings: new Dictionary<string, string?> { ["ConnectionStrings:Default"] = connection, ["Startup:PrepareData"] = "false" });
        var today = DateOnly.FromDateTime(app.Services.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime);
        await using (var db = fixture.CreateContext(null, connection))
        {
            db.DailyTotals.AddRange(
                new DailyTotal { Day = today.AddDays(-6), Kind = TotalKind.Feature, Name = "food.text", Count = 3 },
                new DailyTotal { Day = today.AddDays(-1), Kind = TotalKind.Ai, Name = "parser", Count = 4, Failures = 1, DurationMs = 5200, Cost = 0.0123m },
                new DailyTotal { Day = today.AddDays(-7), Kind = TotalKind.Feature, Name = "food.voice", Count = 9 });
            await db.SaveChangesAsync();
        }

        var text = new StringWriter();
        (await AdminCommand.RunAsync(app.Services, ["admin", "totals", "--days", "7"], text)).Should().Be(0);
        text.ToString().ReplaceLineEndings("\n").Should().Be($"""
            {today.AddDays(-1):yyyy-MM-dd}
              ai        parser  4  1 failed  5200 ms in all  $0.0123
            {today.AddDays(-6):yyyy-MM-dd}
              feature   food.text  3
            2 totals over 7 days (UTC).

            """.ReplaceLineEndings("\n"));

        var json = new StringWriter();
        (await AdminCommand.RunAsync(app.Services, ["admin", "totals", "--json"], json)).Should().Be(0);
        JsonDocument.Parse(json.ToString()).RootElement.GetArrayLength().Should().Be(3, "30 days unless told otherwise");

        foreach (var days in new[] { "0", "401", "x", "-1" })
        {
            (await AdminCommand.RunAsync(app.Services, ["admin", "totals", "--days", days], new StringWriter())).Should().Be(2, days);
        }
    }

    [Fact]
    public async Task The_table_has_a_day_and_no_column_for_a_person_or_a_time()
    {
        await using var db = fixture.CreateContext(null);

        db.Model.FindEntityType(typeof(DailyTotal))!.GetProperties().Select(p => (p.Name, p.ClrType)).Should().BeEquivalentTo(new[]
        {
            ("Day", typeof(DateOnly)), ("Kind", typeof(TotalKind)), ("Name", typeof(string)), ("Count", typeof(long)),
            ("Failures", typeof(long)), ("DurationMs", typeof(long)), ("Cost", typeof(decimal)),
        });
    }
}
