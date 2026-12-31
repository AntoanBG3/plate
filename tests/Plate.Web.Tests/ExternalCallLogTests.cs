using System.Net;
using FluentAssertions;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Core.Onboarding;
using Plate.Core.Summary;
using Plate.Web.Integrations;
using Microsoft.Extensions.Logging;

namespace Plate.Web.Tests;

/// <summary>Every retry and failure of an outside call leaves a log line, without what was sent or received (SPEC 6).</summary>
public class ExternalCallLogTests
{
    private const string Typed = "secretsoup with bread";
    private const string Answer = "secretanswer";
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0];

    /// <summary>One call of each task's client; what it returns doesn't matter here.</summary>
    private static async Task CallAsync(string task, StubOpenRouter stub, TimeSpan? timeout = null)
    {
        var item = new ParsedFoodItem(Typed, Typed, 120, FoodState.NotApplicable, null, null, new Per100g(89, 1.1m, 23, 0.3m));
        switch (task)
        {
            case "parser":
                var parser = stub.Parser();
                parser.AttemptTimeout = timeout ?? parser.AttemptTimeout;
                await parser.ParseAsync(Typed, "sk-secretkey", "openai/gpt-x", default);
                break;
            case "onboarding":
                var assistant = stub.Onboarding();
                assistant.AttemptTimeout = timeout ?? assistant.AttemptTimeout;
                var draft = new OnboardingDraft();
                await assistant.NextAsync(new OnboardingContext(draft, draft.Missing(), [], [new ChatLine(true, Typed)], false, 2026), "sk-secretkey", "openai/gpt-x", default);
                break;
            case "weekly":
                var writer = new OpenRouterWeeklySummaryWriter(stub.Client(), stub.Catalog(), stub.Logs.CreateLogger<OpenRouterWeeklySummaryWriter>());
                writer.AttemptTimeout = timeout ?? writer.AttemptTimeout;
                var facts = new WeekFacts(new DateOnly(2026, 9, 28), Goal.Cut, 0.5m, false, null, null, (82.4m, 82m), 5, 3, 51, [Typed], []);
                await writer.WriteAsync(facts, false, "sk-secretkey", "openai/gpt-x", default);
                break;
            case "label":
                var reader = stub.Label();
                reader.AttemptTimeout = timeout ?? reader.AttemptTimeout;
                await reader.ReadAsync([new LabelImage(Jpeg, "image/jpeg")], "sk-secretkey", "openai/gpt-x", default);
                break;
            case "photo":
                var photos = stub.MealPhoto();
                photos.AttemptTimeout = timeout ?? photos.AttemptTimeout;
                await photos.ReadAsync(new LabelImage(Jpeg, "image/jpeg"), Typed, "sk-secretkey", "openai/gpt-x", default);
                break;
            case "transcriber":
                var transcriber = stub.Transcriber();
                transcriber.AttemptTimeout = timeout ?? transcriber.AttemptTimeout;
                await transcriber.TranscribeAsync(Jpeg, "sk-secretkey", "openai/gpt-x", default);
                break;
            case "estimator":
                var estimator = stub.Estimator();
                estimator.AttemptTimeout = timeout ?? estimator.AttemptTimeout;
                await estimator.EstimateAsync(Typed, [new EstimateRequest(Typed, Typed, 100, FoodState.NotApplicable, null, [])], "sk-secretkey", "openai/gpt-x", default);
                break;
            case "namer":
                await stub.Namer().NameBatchAsync([new NameRequest(Typed, Typed, null, FoodState.NotApplicable)], "sk-secretkey", "openai/gpt-x", default, timeout: timeout);
                break;
            case "matcher":
                var decider = new OpenRouterFoodMatchDecider(stub.Client(), stub.Logs.CreateLogger<OpenRouterFoodMatchDecider>());
                decider.Timeout = timeout ?? decider.Timeout;
                await decider.DecideAsync(Typed, [new MatchQuestion(item, [new MatchCandidate(1, Typed, null, null, item.Estimated)])], "sk-secretkey", "openai/gpt-x", default);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(task));
        }
    }

    private static void ShouldHoldNothingPrivate(IEnumerable<LogLine> lines) =>
        lines.Should().NotContain(l => l.Text.Contains("secret") || l.Exception != null, "the lines say how a call went, never what was in it");

    [Theory]
    [InlineData("parser")]
    [InlineData("onboarding")]
    [InlineData("weekly")]
    [InlineData("label")]
    [InlineData("photo")]
    [InlineData("transcriber")]
    [InlineData("estimator")]
    public async Task A_server_error_logs_the_retry_and_then_the_failure(string task)
    {
        using var logs = new LogCapture();
        await CallAsync(task, new StubOpenRouter(HttpStatusCode.BadGateway, Answer) { Logs = logs.Factory() });

        var lines = logs.Starting("AI call ");
        lines.Select(l => l.Level).Should().Equal(LogLevel.Warning, LogLevel.Warning);
        lines[0].Text.Should().MatchRegex($@"^AI call retrying: task {task}, model openai/gpt-x, attempt 1, status 502, \d+ ms, error status$");
        lines[1].Text.Should().MatchRegex($@"^AI call failed: task {task}, model openai/gpt-x, attempt 2, status 502, \d+ ms, error status$");
        ShouldHoldNothingPrivate(lines);
    }

    [Theory]
    [InlineData("namer")]
    [InlineData("matcher")]
    public async Task A_task_without_a_retry_logs_one_failure(string task)
    {
        using var logs = new LogCapture();
        await CallAsync(task, new StubOpenRouter(HttpStatusCode.BadGateway, Answer) { Logs = logs.Factory() });

        var lines = logs.Starting("AI call ");
        lines.Should().ContainSingle().Which.Text.Should()
            .MatchRegex($@"^AI call failed: task {task}, model openai/gpt-x, attempt 1, status 502, \d+ ms, error status$");
        ShouldHoldNothingPrivate(lines);
    }

    [Theory]
    [InlineData("parser", true)]
    [InlineData("onboarding", true)]
    [InlineData("weekly", true)]
    [InlineData("label", false)]
    [InlineData("transcriber", false)]
    [InlineData("estimator", false)]
    [InlineData("namer", false)]
    [InlineData("matcher", false)]
    public async Task A_timeout_is_logged_with_its_time(string task, bool retried)
    {
        using var logs = new LogCapture();
        var stub = new StubOpenRouter { Logs = logs.Factory(), Delay = TimeSpan.FromSeconds(30) };
        await CallAsync(task, stub, TimeSpan.FromMilliseconds(60));

        var lines = logs.Starting("AI call ");
        lines.Select(l => l.Text.Split(':')[0]).Should().Equal(retried ? ["AI call retrying", "AI call failed"] : ["AI call failed"]);
        lines.Should().OnlyContain(l => l.Text.Contains($"task {task}, model openai/gpt-x") && l.Text.Contains("status none") && l.Text.EndsWith("timed out"));
        int.Parse(System.Text.RegularExpressions.Regex.Match(lines[0].Text, @"(\d+) ms").Groups[1].Value).Should().BeInRange(40, 20_000);
        ShouldHoldNothingPrivate(lines);
    }

    [Theory]
    [InlineData("parser")]
    [InlineData("onboarding")]
    [InlineData("weekly")]
    [InlineData("label")]
    [InlineData("photo")]
    [InlineData("transcriber")]
    [InlineData("estimator")]
    [InlineData("namer")]
    [InlineData("matcher")]
    public async Task An_unreadable_answer_is_logged_as_a_failure(string task)
    {
        using var logs = new LogCapture();
        await CallAsync(task, new StubOpenRouter(completion: StubOpenRouter.Completion(Answer)) { Logs = logs.Factory() });

        var lines = logs.Starting("AI call ");
        lines.Should().ContainSingle().Which.Text.Should()
            .MatchRegex($@"^AI call failed: task {task}, model openai/gpt-x, attempt 1, status 200, \d+ ms, unreadable answer$");
        ShouldHoldNothingPrivate(lines);
    }

    [Theory]
    [InlineData("parser")]
    [InlineData("onboarding")]
    [InlineData("weekly")]
    [InlineData("label")]
    [InlineData("photo")]
    [InlineData("transcriber")]
    [InlineData("estimator")]
    [InlineData("namer")]
    [InlineData("matcher")]
    public async Task A_page_in_place_of_an_answer_is_an_unreadable_answer(string task)
    {
        using var logs = new LogCapture();

        await CallAsync(task, new StubOpenRouter(completion: "<html>secret proxy page</html>") { Logs = logs.Factory() });

        var lines = logs.Starting("AI call ");
        lines.Should().ContainSingle().Which.Text.Should().Contain("AI call failed").And.Contain("status 200").And.EndWith("unreadable answer");
        ShouldHoldNothingPrivate(lines);
    }

    private sealed class Throwing : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => throw new InvalidOperationException("secret");
    }

    [Fact]
    public async Task A_failure_the_client_does_not_handle_is_logged_and_still_thrown()
    {
        using var logs = new LogCapture();
        var http = new HttpClient(new Throwing()) { BaseAddress = new Uri("https://openrouter.test/") };
        var parser = new OpenRouterFoodParser(http, new StubOpenRouter().Catalog(), logs.Factory().CreateLogger<OpenRouterFoodParser>());

        await parser.Awaiting(p => p.ParseAsync(Typed, "sk-secretkey", "openai/gpt-x", default)).Should().ThrowAsync<InvalidOperationException>();

        var lines = logs.Starting("AI call ");
        lines.Should().ContainSingle().Which.Text.Should().EndWith("InvalidOperationException").And.Contain("status none");
        ShouldHoldNothingPrivate(lines);
    }

    [Fact]
    public async Task A_dropped_connection_names_the_kind_of_failure()
    {
        using var logs = new LogCapture();
        // Nothing listens on the discard port.
        var http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:9/") };
        var parser = new OpenRouterFoodParser(http, new StubOpenRouter().Catalog(), logs.Factory().CreateLogger<OpenRouterFoodParser>());

        await parser.ParseAsync(Typed, "sk-secretkey", "openai/gpt-x", default);

        var lines = logs.Starting("AI call ");
        lines.Select(l => l.Text.Split(':')[0]).Should().Equal("AI call retrying", "AI call failed");
        lines.Should().OnlyContain(l => l.Text.Contains("status none") && l.Text.EndsWith("no answer (ConnectionError)"));
        ShouldHoldNothingPrivate(lines);
    }

    [Fact]
    public async Task Giving_up_before_the_answer_is_not_a_failure()
    {
        using var logs = new LogCapture();
        using var left = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        var stub = new StubOpenRouter { Logs = logs.Factory(), Delay = TimeSpan.FromSeconds(30) };

        await stub.Parser().Awaiting(p => p.ParseAsync(Typed, "k", "openai/gpt-x", left.Token)).Should().ThrowAsync<OperationCanceledException>();

        logs.Starting("AI call ").Should().BeEmpty();
    }

    [Fact]
    public async Task An_answer_without_food_and_a_good_answer_log_no_failure()
    {
        using var logs = new LogCapture();
        await CallAsync("parser", new StubOpenRouter(completion: StubOpenRouter.Completion("""{"items":[]}""")) { Logs = logs.Factory() });
        await CallAsync("parser", new StubOpenRouter { Logs = logs.Factory() });

        logs.Starting("AI call ").Should().BeEmpty();
    }

    [Fact]
    public async Task A_model_list_that_cannot_be_loaded_is_logged()
    {
        using var logs = new LogCapture();
        await new StubOpenRouter { ModelsDown = true, Logs = logs.Factory() }.Catalog().ListAsync(default);

        logs.Starting("AI call ").Should().ContainSingle().Which.Text.Should()
            .MatchRegex(@"^AI call failed: task models, model none, attempt 1, status none, \d+ ms, no answer \(Unknown\)$");
    }

    private const string Barcode = "4006381333931";

    private static (OpenFoodFactsClient Client, LogCapture Logs) OpenFoodFacts(HttpStatusCode status, string body = "{}", TimeSpan? delay = null)
    {
        var logs = new LogCapture();
        var http = new HttpClient(new Fixed(status, body, delay)) { BaseAddress = new Uri("https://off.test/"), Timeout = TimeSpan.FromMilliseconds(delay is null ? 10_000 : 60) };
        return (new OpenFoodFactsClient(http, logs.Factory().CreateLogger<OpenFoodFactsClient>()), logs);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, "{}", LogLevel.Information, "answered, status 200")]
    [InlineData(HttpStatusCode.NotFound, "{}", LogLevel.Information, "not found, status 404")]
    [InlineData(HttpStatusCode.TooManyRequests, "{}", LogLevel.Warning, "rate limited, status 429")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "{}", LogLevel.Warning, "error status, status 503")]
    [InlineData(HttpStatusCode.OK, "<secret>", LogLevel.Warning, "unreadable answer, status 200")]
    public async Task An_open_food_facts_request_logs_its_outcome_without_what_was_looked_up(HttpStatusCode status, string body, LogLevel level, string outcome)
    {
        var (client, logs) = OpenFoodFacts(status, body);

        await client.GetByBarcodeAsync(Barcode, default);
        await client.SearchAsync("secret yoghurt", default);

        var lines = logs.Starting("Open Food Facts product: ").Concat(logs.Starting("Open Food Facts search: ")).ToList();
        lines.Should().HaveCount(2).And.OnlyContain(l => l.Level == level);
        lines[0].Text.Should().MatchRegex($@"^Open Food Facts product: {outcome}, \d+ ms$");
        lines[1].Text.Should().MatchRegex($@"^Open Food Facts search: {outcome}, \d+ ms$");
        logs.Lines.Should().NotContain(l => l.Text.Contains(Barcode));
        ShouldHoldNothingPrivate(logs.Lines);
    }

    [Fact]
    public async Task A_slow_open_food_facts_answer_is_logged_as_timed_out()
    {
        var (client, logs) = OpenFoodFacts(HttpStatusCode.OK, delay: TimeSpan.FromSeconds(30));

        (await client.GetByBarcodeAsync(Barcode, default)).Status.Should().Be(LookupStatus.Unavailable);

        logs.Starting("Open Food Facts product: ").Should().ContainSingle().Which.Text.Should().MatchRegex(@"timed out, status none, \d+ ms$");
        logs.Lines.Should().NotContain(l => l.Text.Contains(Barcode));
    }

    private sealed class Fixed(HttpStatusCode status, string body, TimeSpan? delay) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            await Task.Delay(delay ?? TimeSpan.Zero, ct);
            return new HttpResponseMessage(status) { Content = new StringContent(body) };
        }
    }
}
