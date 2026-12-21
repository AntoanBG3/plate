using System.Net;
using FluentAssertions;
using Plate.Core.Nutrition;
using Plate.Web.Data;
using Plate.Web.Features.Feedback;
using Plate.Web.Integrations;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Plate.Web.Tests;

/// <summary>Foods with no database match get their values from the estimator model, not the parser (SPEC 6.1 step 6).</summary>
public class FoodEstimatorTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string Text = "200g chicken breast raw, 50g zzqx";
    private static readonly Per100g Kebab = new(250, 12, 22, 12.5m, 1.5m, 4);

    [Fact]
    public async Task An_unmatched_row_gets_the_estimators_values_and_matched_rows_are_not_sent()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.Estimator.Answer = _ => new FoodEstimates([Kebab], "test/estimator");

        var outcome = await s.ParseRuns.ParseAsync(Text, default);

        var request = s.Estimator.Calls.Should().ContainSingle().Which.Should().ContainSingle("only the unmatched row is estimated").Which;
        request.Typed.Should().Be("zzqx");
        request.Grams.Should().Be(50);
        outcome.Items[0].FoodItemId.Should().NotBeNull();
        outcome.Items[0].EstimateModel.Should().BeNull();
        outcome.Items[1].Per100.Should().Be(Kebab);
        outcome.Items[1].Grams.Should().Be(50, "the estimator gives values, not grams");
        outcome.Items[1].EstimateModel.Should().Be("test/estimator");

        var run = await s.Db.ParseRuns.SingleAsync(r => r.Id == outcome.RunId);
        var resolved = FeedbackJson.Read<List<ResolvedRow>>(run.Resolved)!;
        resolved[1].Per100.Should().Be(Kebab);
        resolved[1].EstimateModel.Should().Be("test/estimator");
        resolved[0].EstimateModel.Should().BeNull();
    }

    [Fact]
    public async Task The_closest_database_foods_go_with_the_request()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        await s.ParseRuns.ParseAsync("100g chicken pie zzqx", default);

        var request = s.Estimator.Calls.Should().ContainSingle().Which.Single();
        request.Nearby.Should().NotBeEmpty().And.HaveCountLessThanOrEqualTo(5);
        request.Nearby.Should().OnlyContain(f => f.Per100.Kcal >= 0 && f.Name.Length > 0);
    }

    [Fact]
    public async Task No_answer_or_impossible_values_keep_the_parsers_values()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var parsers = (await s.ParseRuns.ParseAsync(Text, default)).Items[1].Per100;

        s.Estimator.Answer = _ => new FoodEstimates([new Per100g(2000, 10, 10, 10)], "test/estimator");
        var impossible = (await s.ParseRuns.ParseAsync(Text, default)).Items[1];
        s.Estimator.Answer = _ => new FoodEstimates([null], "test/estimator");
        var missing = (await s.ParseRuns.ParseAsync(Text, default)).Items[1];

        s.Estimator.Answer = _ => new FoodEstimates([], "test/estimator");
        var failed = (await s.ParseRuns.ParseAsync(Text, default)).Items[1];

        s.Estimator.Calls.Should().HaveCount(4);
        foreach (var row in new[] { impossible, missing, failed })
        {
            row.Per100.Should().Be(parsers);
            row.EstimateModel.Should().BeNull();
            row.Notes.Select(n => n.Format).Should().Contain(NoEstimateNote);
        }
    }

    private const string NoEstimateNote = "The detailed estimate didn't come back, so these are rough numbers. Check them.";

    [Fact]
    public async Task Only_a_row_the_estimator_was_asked_about_and_did_not_answer_says_so()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        // No answer at all: the estimator is off or has no key, so nothing was asked.
        s.Estimator.Answer = _ => null;
        var off = (await s.ParseRuns.ParseAsync(Text, default)).Items[1];
        s.Estimator.Answer = _ => new FoodEstimates([Kebab], "test/estimator");
        var answered = (await s.ParseRuns.ParseAsync(Text, default)).Items;
        s.Estimator.Answer = _ => new FoodEstimates([], "test/estimator");
        var outcome = await s.ParseRuns.ParseAsync(Text, default);

        off.Notes.Select(n => n.Format).Should().NotContain(NoEstimateNote);
        answered.SelectMany(r => r.Notes).Select(n => n.Format).Should().NotContain(NoEstimateNote);
        outcome.Items[0].Notes.Select(n => n.Format).Should().NotContain(NoEstimateNote, "a matched row is never estimated");
        // The note is stored with the run, so the review reads the same after a reload.
        var run = await s.Db.ParseRuns.SingleAsync(r => r.Id == outcome.RunId);
        FeedbackJson.Read<List<ResolvedRow>>(run.Resolved)![1].ReviewNotes!.Select(n => n.Format).Should().Contain(NoEstimateNote);
    }

    [Fact]
    public async Task The_macros_note_follows_the_estimators_values()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        const string note = "The calories don't add up from the macros.";

        s.Estimator.Answer = _ => new FoodEstimates([new Per100g(500, 5, 5, 5)], "test/estimator");
        var off = (await s.ParseRuns.ParseAsync(Text, default)).Items[1];
        s.Estimator.Answer = _ => new FoodEstimates([Kebab], "test/estimator");
        var fits = (await s.ParseRuns.ParseAsync(Text, default)).Items[1];

        off.Notes.Select(n => n.Format).Should().Contain(note);
        fits.Notes.Select(n => n.Format).Should().NotContain(note).And.Contain("No database match, so these numbers are the AI's estimate.");
    }

    [Fact]
    public void Reads_the_persisted_estimate_model()
    {
        const string json = """
            {"description":"Голям дюнер","per100":{"kcal":250},"confidence":"Low","notes":[],"estimateModel":"google/gemini-4-carbon"}
            """;

        FeedbackJson.Read<ResolvedRow>(json)!.EstimateModel.Should().Be("google/gemini-4-carbon");
    }

    private static OpenRouterSettings Store(UserScope s, string key = "", string model = "") =>
        new(s.Db, new FixedCurrentUser(s.UserId), new EphemeralDataProtectionProvider(),
            Options.Create(new OpenRouterOptions { ApiKey = key, Model = model }), new StubOpenRouter().Catalog(),
            TimeProvider.System, NullLogger<OpenRouterSettings>.Instance);

    [Fact]
    public async Task The_namer_and_the_estimator_reading_settings_at_once_share_one_query()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var store = Store(s, "sk-or-v1-estimator-test-0123456789", "openai/gpt-x");

        // Two reads before anything is loaded, as the namer and the estimator make them: two queries at once on one
        // DbContext would throw.
        var models = await Task.WhenAll(store.GetModelAsync(AiTask.Estimator, default), store.GetModelAsync(AiTask.Parser, default));

        models.Should().HaveCount(2);
    }

    [Fact]
    public async Task A_parse_with_the_real_namer_and_estimator_calls_both_at_once()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        // One answer that both readers accept: no names (the database names stay) and the kebab for "zzqx".
        var stub = new StubOpenRouter(completion: StubOpenRouter.Completion(
            """{"names":[],"estimates":[{"index":0,"kcal":250,"protein":12,"carbs":22,"fat":12.5,"fiber":1.5,"saturatedFat":4}]}"""));
        var services = new ServiceCollection().AddSingleton(stub.Namer()).AddSingleton(stub.Estimator()).BuildServiceProvider();
        // Settings not loaded yet, so the namer and the estimator are the first to ask, at the same time.
        var store = Store(s, "sk-or-v1-estimator-test-0123456789", "openai/gpt-x");
        var service = new ParseRunService(s.Db, new FixedCurrentUser(s.UserId), new FakeFoodParser(), s.Matcher, new SwitchingFoodNamer(store, services),
            TimeProvider.System, NullLogger<ParseRunService>.Instance, new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions()),
            s.Repeat, new SwitchingFoodEstimator(store, services));

        var outcome = await service.ParseAsync(Text, default);

        outcome.Items[0].FoodItemId.Should().NotBeNull();
        outcome.Items[1].Per100.Should().Be(Kebab);
        stub.Calls.Should().Be(2, "one namer call and one estimator call");
    }

    [Fact]
    public async Task The_estimator_defaults_to_the_parsers_model_and_off_makes_no_call()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        await s.Db.AppSettings.Where(x => x.Name.StartsWith("OpenRouter:")).ExecuteDeleteAsync();
        try
        {
            var store = Store(s, "sk-or-v1-estimator-test-0123456789", "openai/gpt-x");
            (await store.GetModelAsync(AiTask.Estimator, default)).Should().Be("openai/gpt-x");
            (await store.ListModelsAsync(AiTask.Estimator, default))!.First().Id.Should().Be(AiTasks.Off);

            await store.SetModelAsync(AiTask.Estimator, AiTasks.Off, default);
            // No services at all: asking for the OpenRouter client would throw.
            var estimator = new SwitchingFoodEstimator(store, new ServiceCollection().BuildServiceProvider());
            (await estimator.EstimateAsync("zzqx", [new EstimateRequest("zzqx", "zzqx", 50, FoodState.NotApplicable, null, [])], default)).Should().BeNull();
        }
        finally
        {
            await s.Db.AppSettings.Where(x => x.Name.StartsWith("OpenRouter:")).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task CreateReview_defers_estimating_and_EstimateReview_runs_once_and_persists()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.Estimator.Answer = _ => new FoodEstimates([Kebab], "test/estimator");

        var draft = await s.ParseRuns.CreateReviewAsync(new DateOnly(2026, 11, 29), Plate.Core.Domain.Meal.Lunch, Text, default);

        draft.PendingEstimate.Should().BeTrue("unmatched rows refine in the background on Check foods");
        s.Estimator.Calls.Should().BeEmpty("CreateReviewAsync returns before calling the estimator");
        draft.Items[1].Per100.Should().NotBe(Kebab, "rough parser numbers stand until the estimate arrives");

        var updates = await s.ParseRuns.EstimateReviewAsync(draft.ParseRunId!.Value, draft.RequestId, default);
        updates.Should().ContainSingle();
        updates![0].Index.Should().Be(1);
        updates[0].Per100.Should().Be(Kebab);
        updates[0].EstimateModel.Should().Be("test/estimator");
        s.Estimator.Calls.Should().ContainSingle();

        // Reloading Check foods or calling EstimateReviewAsync again reuses the persisted estimate without a second AI call.
        var reloaded = await s.ParseRuns.ReviewAsync(draft.ParseRunId, draft.RequestId, default);
        reloaded!.PendingEstimate.Should().BeFalse();
        reloaded.Items[1].Per100.Should().Be(Kebab);
        var again = await s.ParseRuns.EstimateReviewAsync(draft.ParseRunId.Value, draft.RequestId, default);
        again.Should().ContainSingle().Which.Per100.Should().Be(Kebab);
        s.Estimator.Calls.Should().ContainSingle("a reload never triggers a second estimator call");
    }

    [Fact]
    public async Task EstimateReview_enforces_ownership_and_skips_already_confirmed_runs()
    {
        await using var owner = new UserScope(fixture, await fixture.CreateUserAsync());
        await using var other = new UserScope(fixture, await fixture.CreateUserAsync());
        owner.Estimator.Answer = _ => new FoodEstimates([Kebab], "test/estimator");

        var draft = await owner.ParseRuns.CreateReviewAsync(new DateOnly(2026, 11, 29), Plate.Core.Domain.Meal.Dinner, Text, default);

        // Another user gets null (404).
        (await other.ParseRuns.EstimateReviewAsync(draft.ParseRunId!.Value, draft.RequestId, default)).Should().BeNull();
        // Wrong requestId gets null (404).
        (await owner.ParseRuns.EstimateReviewAsync(draft.ParseRunId.Value, Guid.NewGuid(), default)).Should().BeNull();

        // Saving before the estimate completes skips running the estimator.
        var saved = draft.Items.Select(i => new SavedItem(true, i.Description, i.Grams, i.Per100, i.FoodItemId)).ToList();
        await owner.ParseRuns.ConfirmAsync(draft.ParseRunId, saved, default);
        await owner.Db.SaveChangesAsync();

        var afterConfirm = await owner.ParseRuns.EstimateReviewAsync(draft.ParseRunId.Value, draft.RequestId, default);
        afterConfirm.Should().BeEmpty();
        owner.Estimator.Calls.Should().BeEmpty();
    }
}

public class OpenRouterFoodEstimatorTests
{
    private static readonly EstimateRequest[] Two =
    [
        new("голям дюнер", "large doner kebab", 400, FoodState.Cooked, null, [new NearbyFood("Дюнер с пилешко", new Per100g(215, 11, 20, 10))]),
        new("закуска с лютеница", "pastry with lyutenitsa", 90, FoodState.Cooked, "baked", []),
    ];

    [Fact]
    public async Task Sends_each_food_with_its_nearby_foods_and_a_strict_schema()
    {
        var stub = new StubOpenRouter(completion: StubOpenRouter.Completion("""
            {"estimates":[{"index":0,"kcal":230,"protein":11.5,"carbs":21,"fat":11,"fiber":1.4,"saturatedFat":3.2},
                          {"index":1,"kcal":330,"protein":8,"carbs":38,"fat":16,"fiber":null,"saturatedFat":null}]}
            """));

        var answer = await stub.Estimator().EstimateAsync("голям дюнер и закуска с лютеница", Two, "sk-or-v1-key", "openai/gpt-x", default);

        answer!.Model.Should().Be("openai/gpt-x");
        answer.Values.Should().Equal(new Per100g(230, 11.5m, 21, 11, 1.4m, 3.2m), new Per100g(330, 8, 38, 16));
        stub.Calls.Should().Be(1);
        var body = stub.SentBody!;
        body["response_format"]!["json_schema"]!["strict"]!.GetValue<bool>().Should().BeTrue();
        var sent = body["messages"]![1]!["content"]!.GetValue<string>();
        sent.Should().Contain("голям дюнер и закуска с лютеница").And.Contain("Дюнер с пилешко").And.Contain("215");
    }

    [Fact]
    public async Task Answers_follow_their_index_and_incomplete_ones_are_null()
    {
        var stub = new StubOpenRouter(completion: StubOpenRouter.Completion("""
            {"estimates":[{"index":1,"kcal":330,"protein":8,"carbs":38,"fat":16,"fiber":null,"saturatedFat":null},
                          {"index":1,"kcal":1,"protein":1,"carbs":1,"fat":1,"fiber":null,"saturatedFat":null},
                          {"index":0,"kcal":230,"protein":null,"carbs":21,"fat":11,"fiber":null,"saturatedFat":null},
                          {"index":7,"kcal":230,"protein":1,"carbs":21,"fat":11,"fiber":null,"saturatedFat":null}]}
            """));

        (await stub.Estimator().EstimateAsync("x", Two, "k", "openai/gpt-x", default))!.Values.Should().Equal(null, new Per100g(330, 8, 38, 16));
    }

    [Fact]
    public async Task An_unreadable_answer_gives_no_values_and_no_retry()
    {
        var stub = new StubOpenRouter(HttpStatusCode.OK, StubOpenRouter.Completion("not json"));

        (await stub.Estimator().EstimateAsync("x", Two, "k", "openai/gpt-x", default)).Values.Should().BeEmpty();
        stub.Calls.Should().Be(1);
    }

    [Fact]
    public async Task A_server_error_retries_once_and_returns_the_second_answer()
    {
        var stub = new StubOpenRouter(HttpStatusCode.OK, StubOpenRouter.Completion("""
            {"estimates":[{"index":0,"kcal":230,"protein":11.5,"carbs":21,"fat":11,"fiber":null,"saturatedFat":null},
                          {"index":1,"kcal":330,"protein":8,"carbs":38,"fat":16,"fiber":null,"saturatedFat":null}]}
            """));
        stub.Statuses.Enqueue(HttpStatusCode.BadGateway);

        var answer = await stub.Estimator().EstimateAsync("x", Two, "k", "openai/gpt-x", default);

        answer.Values.Should().Equal(new Per100g(230, 11.5m, 21, 11), new Per100g(330, 8, 38, 16));
        stub.Calls.Should().Be(2);
    }

    [Fact]
    public async Task A_persistent_server_error_fails_after_one_retry()
    {
        var stub = new StubOpenRouter(HttpStatusCode.InternalServerError, "{}");

        (await stub.Estimator().EstimateAsync("x", Two, "k", "openai/gpt-x", default)).Values.Should().BeEmpty();
        stub.Calls.Should().Be(2);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task A_client_error_does_not_retry(HttpStatusCode status)
    {
        var stub = new StubOpenRouter(status, "{}");

        (await stub.Estimator().EstimateAsync("x", Two, "k", "openai/gpt-x", default)).Values.Should().BeEmpty();
        stub.Calls.Should().Be(1);
    }

    [Fact]
    public async Task A_network_error_retries_once_and_returns_the_second_answer()
    {
        var handler = new FlakyHandler(failures: 1, StubOpenRouter.Completion("""
            {"estimates":[{"index":0,"kcal":230,"protein":11.5,"carbs":21,"fat":11,"fiber":null,"saturatedFat":null},
                          {"index":1,"kcal":330,"protein":8,"carbs":38,"fat":16,"fiber":null,"saturatedFat":null}]}
            """));
        var estimator = new OpenRouterFoodEstimator(new HttpClient(handler) { BaseAddress = new Uri("https://openrouter.test/api/v1/") },
            new StubOpenRouter().Catalog(), NullLogger<OpenRouterFoodEstimator>.Instance);

        var answer = await estimator.EstimateAsync("x", Two, "k", "openai/gpt-x", default);

        answer.Values.Should().Equal(new Per100g(230, 11.5m, 21, 11), new Per100g(330, 8, 38, 16));
        handler.Calls.Should().Be(2);
    }

    [Fact]
    public async Task A_persistent_network_error_fails_after_one_retry()
    {
        var handler = new FlakyHandler(failures: 5, "{}");
        var estimator = new OpenRouterFoodEstimator(new HttpClient(handler) { BaseAddress = new Uri("https://openrouter.test/api/v1/") },
            new StubOpenRouter().Catalog(), NullLogger<OpenRouterFoodEstimator>.Instance);

        (await estimator.EstimateAsync("x", Two, "k", "openai/gpt-x", default)).Values.Should().BeEmpty();
        handler.Calls.Should().Be(2);
    }

    [Fact]
    public async Task A_slow_answer_gives_no_values_and_does_not_retry()
    {
        var stub = new StubOpenRouter(completion: StubOpenRouter.Completion("""{"estimates":[]}""")) { Delay = TimeSpan.FromSeconds(5) };
        var estimator = stub.Estimator();
        estimator.AttemptTimeout = TimeSpan.FromMilliseconds(50);

        (await estimator.EstimateAsync("x", Two, "k", "openai/gpt-x", default)).Values.Should().BeEmpty();
        stub.Calls.Should().Be(1);
    }

    private sealed class FlakyHandler(int failures, string successBody) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            if (Calls <= failures)
            {
                throw new HttpRequestException(HttpRequestError.ConnectionError, "transient connection failure");
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(successBody, System.Text.Encoding.UTF8, "application/json"),
            });
        }
    }
}
