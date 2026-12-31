using System.Net;
using System.Text.Json.Nodes;
using FluentAssertions;
using Plate.Core.Nutrition;
using Plate.Web.Integrations;
using Microsoft.Extensions.Logging.Abstractions;

namespace Plate.Web.Tests;

public class FoodMatchRequestTests
{
    private static readonly MatchQuestion Chicken = new(
        new ParsedFoodItem("chicken breast, skinless", "пилешко филе", 200, FoodState.Cooked, "на скара", null, new Per100g(165, 31, 0, 3.6m)),
        [
            new MatchCandidate(11, "Chicken, breast, roasted", "Пилешко филе, печено", null, new Per100g(165, 31, 0, 3.6m)),
            new MatchCandidate(12, "Chicken, breast, raw", "Пилешко филе, сурово", null, new Per100g(120, 22.5m, 0, 2.6m)),
        ]);

    private static readonly MatchQuestion Rice = new(
        new ParsedFoodItem("white rice", "ориз", 150, FoodState.Cooked, null, null, new Per100g(130, 2.7m, 28, 0.3m)),
        [new MatchCandidate(13, "Rice, white, cooked", null, null, new Per100g(130, 2.7m, 28, 0.3m))]);

    private static JsonNode Answers(string answers) =>
        JsonNode.Parse("""{"model":"example/decider-1.13-20260917","answers":{""" + answers + """},"usage":{"input_tokens":900,"cost":0.00004}}""")!;

    [Fact]
    public void One_request_holds_every_item_with_a_none_option()
    {
        var body = OpenRouterFoodMatchDecider.Body(StubDecisionsApi.ModelId, "200 г пилешко филе на скара и ориз", [Chicken, Rice]);

        body["model"]!.GetValue<string>().Should().Be("example/decider-1.13");
        body["state"]!["diary_entry"]!.GetValue<string>().Should().Be("200 г пилешко филе на скара и ориз");
        var food = body["state"]!["foods"]!["i0"]!;
        food["as_written"]!.GetValue<string>().Should().Be("пилешко филе");
        food["english"]!.GetValue<string>().Should().Be("chicken breast, skinless");
        food["state"]!.GetValue<string>().Should().Be("cooked");
        food["grams"]!.GetValue<decimal>().Should().Be(200);

        var questions = body["questions"]!.AsObject();
        questions.Select(q => q.Key).Should().Equal("i0", "i1");
        questions["i0"]!["type"]!.GetValue<string>().Should().Be("choice");
        questions["i0"]!["instructions"]!.GetValue<string>().Should().Contain("foods.i0");
        var criteria = questions["i0"]!["criteria"]!.AsObject();
        criteria.Select(c => c.Key).Should().Equal("f11", "f12", "none");
        criteria["f11"]!.GetValue<string>().Should().Contain("Chicken, breast, roasted").And.Contain("Пилешко филе, печено").And.Contain("165 kcal");
        questions["i1"]!["criteria"]!["f13"]!.GetValue<string>().Should().NotContain(" / ");
    }

    [Fact]
    public void Items_without_candidates_get_no_question()
    {
        var body = OpenRouterFoodMatchDecider.Body(StubDecisionsApi.ModelId, "chicken and zzqx", [Chicken, Rice with { Candidates = [] }]);

        body["questions"]!.AsObject().Select(q => q.Key).Should().Equal("i0");
        body["state"]!["foods"]!["i1"].Should().NotBeNull("the item is still context for the others");
    }

    [Fact]
    public void Picks_none_and_confidence_are_read_per_item()
    {
        var result = OpenRouterFoodMatchDecider.Read(Answers("""
            "i0":{"type":"choice","choice":"f12","confidence":0.91,"probabilities":{"f11":0.04,"f12":0.95,"none":0.01}},
            "i1":{"type":"choice","choice":"none","confidence":0.7,"probabilities":{"f13":0.2,"none":0.8}}
            """), [Chicken, Rice])!;

        result.Model.Should().Be("example/decider-1.13-20260917");
        result.Items.Should().Equal(new MatchDecision(12, 0.91m), new MatchDecision(null, 0.7m));
    }

    [Fact]
    public void An_answer_to_a_question_that_was_not_asked_is_ignored()
    {
        var result = OpenRouterFoodMatchDecider.Read(Answers("""
            "i0":{"type":"choice","choice":"f11","confidence":0.97,"probabilities":{}},
            "i1":{"type":"choice","choice":"none","confidence":0.99,"probabilities":{}}
            """), [Chicken, Rice with { Candidates = [] }])!;

        result.Items[0].Should().Be(new MatchDecision(11, 0.97m));
        result.Items[1].Should().BeNull("the item had no candidates, so it was never a question");
    }

    [Fact]
    public void Unknown_or_missing_answers_leave_that_item_undecided()
    {
        var result = OpenRouterFoodMatchDecider.Read(Answers("""
            "i0":{"type":"choice","choice":"f999","confidence":0.99,"probabilities":{}}
            """), [Chicken, Rice])!;

        result.Items.Should().HaveCount(2).And.OnlyContain(d => d == null);
        OpenRouterFoodMatchDecider.Read(JsonNode.Parse("""{"error":{"code":500}}"""), [Chicken, Rice]).Should().BeNull();
    }
}

/// <summary>A fake Decisions API: answers every request with a fixed status and body, optionally after a delay.</summary>
internal sealed class StubDecisionsApi(HttpStatusCode status = HttpStatusCode.OK, string? body = null, TimeSpan? delay = null) : HttpMessageHandler
{
    /// <summary>Any decision model's id: nothing here calls a real one.</summary>
    public const string ModelId = "example/decider-1.13";

    public const string BananaPick = """
        {"model":"example/decider-1.13-20260917","answers":{"i0":{"type":"choice","choice":"f1","confidence":0.97,"probabilities":{"f1":0.98,"f2":0.01,"none":0.01}}},"usage":{"input_tokens":300,"cost":0.0000126}}
        """;

    public int Calls { get; private set; }
    public Uri? SentUri { get; private set; }
    public string? SentKey { get; private set; }
    public JsonNode? SentBody { get; private set; }
    public bool Cancelled { get; private set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Calls++;
        SentUri = request.RequestUri;
        SentKey = request.Headers.Authorization?.Parameter;
        SentBody = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct));
        if (delay is { } d)
        {
            try
            {
                await Task.Delay(d, ct);
            }
            catch (OperationCanceledException)
            {
                Cancelled = true;
                throw;
            }
        }

        return new HttpResponseMessage(status) { Content = new StringContent(body ?? BananaPick, System.Text.Encoding.UTF8, "application/json") };
    }

    public OpenRouterFoodMatchDecider Decider() =>
        new(new HttpClient(this, disposeHandler: false) { BaseAddress = new Uri("https://openrouter.test/api/v1/") }, NullLogger<OpenRouterFoodMatchDecider>.Instance);
}

public class FoodMatchCallTests
{
    private static readonly MatchQuestion Banana = new(
        new ParsedFoodItem("banana", "банан", 120, FoodState.NotApplicable, null, null, new Per100g(89, 1.1m, 23, 0.3m)),
        [new MatchCandidate(1, "Bananas, raw", "Банани", null, new Per100g(89, 1.1m, 23, 0.3m)), new MatchCandidate(2, "Pepper, banana, raw", null, null, new Per100g(27, 1.7m, 5.4m, 0.5m))]);

    [Fact]
    public async Task Posts_to_the_decisions_endpoint_with_the_key()
    {
        var stub = new StubDecisionsApi();

        var result = await stub.Decider().DecideAsync("a banana", [Banana], "sk-or-v1-key", StubDecisionsApi.ModelId, default);

        stub.SentUri!.AbsolutePath.Should().Be("/api/alpha/decisions");
        stub.SentKey.Should().Be("sk-or-v1-key");
        stub.SentBody!["model"]!.GetValue<string>().Should().Be(StubDecisionsApi.ModelId);
        result!.Items.Should().Equal(new MatchDecision(1, 0.97m));
        result.Model.Should().Be("example/decider-1.13-20260917");
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.BadGateway)]
    public async Task Http_errors_return_null_without_retrying(HttpStatusCode status)
    {
        var stub = new StubDecisionsApi(status, """{"error":{"code":500,"message":"nope"}}""");

        (await stub.Decider().DecideAsync("a banana", [Banana], "sk-or-v1-key", StubDecisionsApi.ModelId, default)).Should().BeNull();
        stub.Calls.Should().Be(1);
    }

    [Fact]
    public async Task A_slow_answer_returns_null_after_the_timeout()
    {
        // The stub would answer after 30 s. The bound on elapsed time is loose on purpose: a shared CI
        // runner can take over a second for the first HTTP call, and the cancelled stub is the real proof.
        var stub = new StubDecisionsApi(delay: TimeSpan.FromSeconds(30));
        var decider = stub.Decider();
        decider.Timeout = TimeSpan.FromMilliseconds(200);

        var clock = System.Diagnostics.Stopwatch.StartNew();
        (await decider.DecideAsync("a banana", [Banana], "sk-or-v1-key", StubDecisionsApi.ModelId, default)).Should().BeNull();
        stub.Cancelled.Should().BeTrue("the decider should give up on the request, not wait for the answer");
        clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10));
    }

    [Theory]
    [InlineData("<html>Bad gateway</html>")]
    [InlineData("[]")]
    [InlineData("""{"answers":[]}""")]
    [InlineData("""{"answers":{"i0":"f1"}}""")]
    public async Task Unreadable_or_wrongly_shaped_answers_return_null(string body)
    {
        var stub = new StubDecisionsApi(body: body);

        (await stub.Decider().DecideAsync("a banana", [Banana], "sk-or-v1-key", StubDecisionsApi.ModelId, default))
            .Should().Match<MatchDecisions?>(d => d == null || d.Items.All(i => i == null));
    }

    [Fact]
    public async Task A_strange_usage_block_does_not_lose_the_answer()
    {
        var stub = new StubDecisionsApi(body: StubDecisionsApi.BananaPick.Replace("\"usage\":{\"input_tokens\":300,\"cost\":0.0000126}", "\"usage\":\"n/a\""));

        (await stub.Decider().DecideAsync("a banana", [Banana], "sk-or-v1-key", StubDecisionsApi.ModelId, default))!
            .Items.Should().Equal(new MatchDecision(1, 0.97m));
    }

    [Fact]
    public async Task The_test_decision_reports_what_went_wrong()
    {
        (await new StubDecisionsApi().Decider().TestAsync("sk-or-v1-key", StubDecisionsApi.ModelId, default)).Should().BeNull();

        var rejected = await new StubDecisionsApi(HttpStatusCode.Unauthorized, """{"error":{"code":401}}""").Decider().TestAsync("sk-or-v1-key", StubDecisionsApi.ModelId, default);
        rejected!.ToString().Should().Contain("rejected the API key (401)");

        var wrong = await new StubDecisionsApi(body: StubDecisionsApi.BananaPick.Replace("\"f1\",\"confidence\"", "\"f2\",\"confidence\"")).Decider().TestAsync("sk-or-v1-key", StubDecisionsApi.ModelId, default);
        wrong.Should().NotBeNull("the matcher picked the banana pepper for a banana");
    }
}
