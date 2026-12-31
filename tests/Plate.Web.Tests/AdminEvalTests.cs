using System.Net;
using System.Reflection;
using FluentAssertions;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Web.Cli;
using Plate.Web.Controllers;
using Plate.Web.Features.Admin;
using Plate.Web.Features.Feedback;
using Plate.Web.Features.Food;
using Plate.Web.Integrations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Plate.Web.Tests;

/// <summary>The admin area's background evaluation, and the guard that keeps admin services behind the admin policy (SPEC 12).</summary>
public class AdminEvalTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    /// <summary>Holds each run until the test lets it finish, reporting one case of three on the way.</summary>
    private sealed class HeldEvaluator : IParseEvaluator
    {
        public TaskCompletionSource Release { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public EvalRequest? Last { get; private set; }
        public (string Parser, string Matcher) Models { get; init; } = ("openai/test", "off");

        public async Task<EvalReport> RunAsync(EvalRequest request, Action<EvalCaseResult, int, int>? onCase, CancellationToken ct)
        {
            Last = request;
            var first = new EvalCaseResult(7, "2 eggs", new AgreementResult(2, 2, 1, 0), 0, null, []);
            onCase?.Invoke(first, 1, 3);
            await Release.Task.WaitAsync(ct);
            return new EvalReport(Models.Parser, Models.Matcher, new AgreementResult(2, 2, 1, 0), 0, [first]);
        }
    }

    /// <summary>Counts runs and reports one case.</summary>
    private sealed class CountingEvaluator(EvalCaseResult result) : IParseEvaluator
    {
        public int Runs { get; private set; }

        public Task<EvalReport> RunAsync(EvalRequest request, Action<EvalCaseResult, int, int>? onCase, CancellationToken ct)
        {
            Runs++;
            onCase?.Invoke(result, 1, 1);
            return Task.FromResult(new EvalReport("openai/test", "off", result.Score, result.RepeatedWrongFoods, [result]));
        }
    }

    private static readonly EvalCaseResult CottageCheese = new(19, "200g cottage cheese", new AgreementResult(1, 0, 1, 0), 0, null,
        [new EvalFresh("cottage cheese", 200, 5, "Извара")],
        [new EvalFresh("cottage cheese", 200, 2591, "Котидж сирене, 2% масленост")]);

    private AppFactory EvalApp(IParseEvaluator evaluator) => new(fixture,
        settings: new Dictionary<string, string?> { ["OpenRouter:ApiKey"] = "sk-or-v1-test-0123456789abcdef" },
        services: s => s.AddScoped(_ => evaluator));

    // "feedback eval --help" once ran a full evaluation, which spends OpenRouter credit.
    [Theory]
    [InlineData(new[] { "--help" }, 0)]
    [InlineData(new[] { "--limt", "5" }, 2)]
    [InlineData(new[] { "--limit" }, 2)]
    public async Task Eval_runs_nothing_for_help_or_an_option_it_does_not_know(string[] options, int exit)
    {
        var evaluator = new CountingEvaluator(CottageCheese);
        using var app = EvalApp(evaluator);
        var output = new StringWriter();

        (await FeedbackCommand.RunAsync(app.Services, ["feedback", "eval", .. options], output)).Should().Be(exit);

        evaluator.Runs.Should().Be(0);
        if (exit == 0)
        {
            output.ToString().Should().Contain("spends OpenRouter credit");
        }
    }

    [Fact]
    public async Task Eval_shows_what_was_saved_beside_what_it_gives_now_for_a_case_that_disagrees()
    {
        var evaluator = new CountingEvaluator(CottageCheese);
        using var app = EvalApp(evaluator);
        var output = new StringWriter();

        (await FeedbackCommand.RunAsync(app.Services, ["feedback", "eval", "--limit", "1", "--flagged"], output)).Should().Be(0);

        evaluator.Runs.Should().Be(1);
        output.ToString().Should().Contain("    saved 200 g cottage cheese → Котидж сирене, 2% масленост #2591")
            .And.Contain("    now   200 g cottage cheese → Извара #5");
    }

    [Fact]
    public async Task One_evaluation_runs_at_a_time_in_the_background_with_its_limit_capped()
    {
        var evaluator = new HeldEvaluator();
        using var app = new AppFactory(fixture,
            settings: new Dictionary<string, string?> { ["OpenRouter:ApiKey"] = "sk-or-v1-test-0123456789abcdef" },
            services: s =>
            {
                s.AddScoped<IParseEvaluator>(_ => evaluator);
                s.AddHttpClient<OpenRouterModels>().ConfigurePrimaryHttpMessageHandler(() => new StubOpenRouter());
            });
        var admin = await AdminTests.UnlockedDevAsync(app);
        (await admin.GetStringAsync("/admin/ai/eval")).Should().Contain("value=\"example/decider-1.14\"", "the matcher choices are OpenRouter's decision models");
        var token = await AppFactory.TokenAsync(admin, "/admin/ai/eval");
        (await AppFactory.PostAsync(admin, "/admin/ai/eval", token, new() { ["matcher"] = "made/up" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await AppFactory.PostAsync(admin, "/admin/ai/eval", token, new() { ["parser"] = "made/up" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var start = await AppFactory.PostAsync(admin, "/admin/ai/eval", token, new() { ["parser"] = "", ["limit"] = "99", ["since"] = "30d", ["matcher"] = "example/decider-1.14" });
        AppFactory.IsRedirectTo(start, "/admin/ai/eval").Should().BeTrue();

        // The run starts on a background thread; wait for its first progress report.
        var running = await StatusAsync(admin, s => s.Contains("1 of 3"));
        running.Should().Contain("Running").And.Contain("1 of 3 meals").And.Contain("hx-trigger=\"every 3s\"");
        (await AppFactory.PostAsync(admin, "/admin/ai/eval", token, new() { ["limit"] = "5" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        evaluator.Last!.Limit.Should().Be(EvalJobs.MaxLimit);
        evaluator.Last.MatcherModel.Should().Be("example/decider-1.14");
        evaluator.Last.Since.Should().BeCloseTo(DateTimeOffset.UtcNow.AddDays(-30), TimeSpan.FromMinutes(1));

        evaluator.Release.SetResult();
        var done = await StatusAsync(admin, s => !s.Contains("Running"));
        done.Should().Contain("same food").And.Contain("1 of 2 amounts").And.Contain("Agreement with the saved log: food 2/2 (100%)").And.Contain("run 7").And.NotContain("hx-trigger", "polling stops when the run ends");
    }

    private static async Task<string> StatusAsync(HttpClient admin, Func<string, bool> until)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            var html = await admin.GetStringAsync("/admin/ai/eval/status");
            if (until(html) || DateTime.UtcNow > deadline)
            {
                return html;
            }

            await Task.Delay(50);
        }
    }

    [Fact]
    public async Task A_model_tried_can_be_taken_into_use_unless_it_is_or_isnt_listed()
    {
        var evaluator = new HeldEvaluator { Models = ("openai/test", "example/decider-1.14") };
        evaluator.Release.SetResult();
        using var app = new AppFactory(fixture,
            settings: new Dictionary<string, string?> { ["OpenRouter:ApiKey"] = "sk-or-v1-test-0123456789abcdef" },
            services: s =>
            {
                s.AddScoped<IParseEvaluator>(_ => evaluator);
                s.AddHttpClient<OpenRouterModels>().ConfigurePrimaryHttpMessageHandler(() => new StubOpenRouter());
            });
        var admin = await AdminTests.UnlockedDevAsync(app);
        var token = await AppFactory.TokenAsync(admin, "/admin/ai/eval");
        await AppFactory.PostAsync(admin, "/admin/ai/eval", token, new() { ["matcher"] = "example/decider-1.14" });
        await StatusAsync(admin, s => !s.Contains("Running"));

        try
        {
            var page = await admin.GetStringAsync("/admin/ai/eval");
            page.Should().Contain("action=\"/admin/ai/model/matcher\"").And.Contain("name=\"modelId\" value=\"example/decider-1.14\"").And.Contain("as matcher")
                .And.NotContain("as parser", "OpenRouter doesn't list that one");

            await using (var scope = app.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<OpenRouterSettings>().SetModelAsync(AiTask.Matcher, "example/decider-1.14", default);
            }

            (await admin.GetStringAsync("/admin/ai/eval")).Should().Contain("Last try").And.NotContain("as matcher", "it is in use");
        }
        finally
        {
            await using var db = fixture.CreateContext(null);
            await db.AppSettings.Where(x => x.Name == AiTasks.SettingName(AiTask.Matcher)).ExecuteDeleteAsync();
        }
    }

    private async Task<ParseRun> RunAsync(bool saved = true, bool photo = false)
    {
        Per100g cheese = new(98, 11, 3.4m, 4.3m);
        var run = new ParseRun
        {
            UserId = await fixture.CreateUserAsync(), CreatedAt = DateTimeOffset.UtcNow, Text = photo ? "" : "200g cottage cheese", FromPhoto = photo, Parsed = FeedbackJson.Write<IReadOnlyList<ParsedFoodItem>>([new("cottage cheese", "cottage cheese", 150, FoodState.NotApplicable, null, null, cheese)]),
            Resolved = FeedbackJson.Write<IReadOnlyList<ResolvedRow>>([new("cottage cheese", 150, cheese, 5, "Fresh cheese", Confidence.High, [], null, null)]),
            Saved = saved ? FeedbackJson.Write<IReadOnlyList<SavedRow>>([new(true, "cottage cheese", 200, cheese, 2591, ParseCorrection.GramsChanged)]) : null,
            ConfirmedAt = saved ? DateTimeOffset.UtcNow : null,
        };
        await using var db = fixture.CreateContext(null);
        db.ParseRuns.Add(run);
        await db.SaveChangesAsync();
        return run;
    }

    [Fact]
    public async Task A_saved_meal_can_be_read_again_on_its_page_without_replacing_the_last_try()
    {
        var evaluator = new HeldEvaluator();
        using var app = EvalApp(evaluator);
        var (run, other) = (await RunAsync(), await RunAsync());
        var admin = await AdminTests.UnlockedDevAsync(app);
        var path = $"/admin/parses/{run.Id}";
        (await admin.GetStringAsync(path)).Should().Contain("Read again with today").And.NotContain("hx-trigger=\"every 2s\"");
        var token = await AppFactory.TokenAsync(admin, path);
        evaluator.Release.SetResult();
        await AppFactory.PostAsync(admin, "/admin/ai/eval", token, new() { ["limit"] = "5" });
        (await StatusAsync(admin, s => !s.Contains("Running"))).Should().Contain("Last try").And.Contain("2 eggs");
        evaluator.Release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        AppFactory.IsRedirectTo(await AppFactory.PostAsync(admin, path + "/again?from=swaps%2F1%2F2", token, []), path + "?from=swaps%2F1%2F2").Should().BeTrue();

        (await admin.GetStringAsync(path + "?from=swaps%2F1%2F2")).Should().Contain($"hx-get=\"{path}/again?from=swaps%2F1%2F2\"").And.Contain("Reading");
        (await admin.GetStringAsync($"/admin/parses/{other.Id}")).Should().Contain("Another try is running").And.NotContain("every 2s");
        (await AppFactory.PostAsync(admin, $"/admin/parses/{other.Id}/again", token, [])).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await AppFactory.PostAsync(admin, "/admin/ai/eval", token, new() { ["limit"] = "5" })).StatusCode.Should().Be(HttpStatusCode.BadRequest, "one runs at a time, whichever it is");
        // The run starts on a background thread.
        await UntilAsync(() => Task.FromResult(evaluator.Last?.RunId is not null));
        (evaluator.Last!.RunId, evaluator.Last.ParserModel, evaluator.Last.MatcherModel).Should().Be((run.Id, null, null));

        evaluator.Release.SetResult();
        await UntilAsync(async () => !(await admin.GetStringAsync(path + "/again")).Contains("every 2s"));
        var done = WebUtility.HtmlDecode(await admin.GetStringAsync(path + "/again"));
        done.Should().Contain("cottage cheese, 150 g (Fresh cheese)", "what was suggested then").And.Contain("With test and no matcher").And.Contain("Read again with today's models");
        (await admin.GetStringAsync("/admin/ai/eval")).Should().Contain("Last try").And.Contain("2 eggs", "the try of many is still there");
        await using var db = fixture.CreateContext(null);
        (await db.AdminAudit.AnyAsync(a => a.Action == AuditActions.Eval && a.Detail == $"meal #{run.Id} again")).Should().BeTrue();
    }

    /// <summary>Answers once it is let go.</summary>
    private sealed class HeldAnswer(Task until, string answer) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            await until.WaitAsync(ct);
            return new(HttpStatusCode.OK) { Content = new StringContent(answer) };
        }
    }

    [Fact]
    public async Task Reading_a_meal_again_is_the_spending_of_who_asked_and_shows_nothing_else_the_account_logged()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        const string answer = """{"model":"meta/muse-ember","choices":[{"message":{"content":"{\"items\":[{\"nameEn\":\"zorblax\",\"nameOriginal\":\"zorblax\",\"grams\":120,\"state\":\"na\",\"kcalPer100g\":89,\"proteinPer100g\":1.1,\"carbsPer100g\":23,\"fatPer100g\":0.3}]}"}}],"usage":{"cost":0.25}}""";
        using var app = new AppFactory(fixture,
            settings: new Dictionary<string, string?> { ["OpenRouter:ApiKey"] = "sk-or-v1-test-0123456789abcdef" },
            services: s =>
            {
                s.AddHttpClient<OpenRouterModels>().ConfigurePrimaryHttpMessageHandler(() => new StubOpenRouter());
                s.AddHttpClient<OpenRouterFoodParser>().ConfigurePrimaryHttpMessageHandler(() => new HeldAnswer(release.Task, answer));
                s.AddHttpClient<OpenRouterFoodMatchDecider>().ConfigurePrimaryHttpMessageHandler(() => new HeldAnswer(release.Task, "{}"));
            });
        var (admin, _, passkey) = await AdminTests.DevAsync(app);
        await AdminTests.UnlockAsync(admin, passkey);
        var run = await RunAsync();
        await using (var db = fixture.CreateContext(null))
        {
            db.FoodLog.Add(new FoodLogEntry { UserId = run.UserId, Date = DateOnly.FromDateTime(DateTime.UtcNow), Description = "A private snack", Grams = 30, Kcal = 90, CreatedAt = run.ConfirmedAt!.Value.AddMinutes(5) });
            await db.SaveChangesAsync();
        }

        var path = $"/admin/parses/{run.Id}";
        await AppFactory.PostAsync(admin, path + "/again", await AppFactory.TokenAsync(admin, path), []);
        // The request that started it is over.
        release.SetResult();
        await UntilAsync(async () => !(await admin.GetStringAsync(path + "/again")).Contains("every 2s"));

        WebUtility.HtmlDecode(await admin.GetStringAsync(path + "/again")).Should().Contain("cottage cheese, 200 g").And.Contain("Zorblax, 120 g").And.NotContain("A private snack");
        var cases = await admin.GetStringAsync("/admin/parses/export?since=1d");
        cases.Should().Contain($"\"runId\":{run.Id},").And.NotContain("A private snack", "nor does the download have it");
        await using var after = fixture.CreateContext(null);
        (await after.AiCalls.IgnoreQueryFilters().Where(c => c.Task == "parser" && (c.UserId == passkey.UserId || c.UserId == run.UserId)).Select(c => new { c.UserId, c.Cost }).ToListAsync())
            .Should().ContainSingle().Which.Should().Be(new { passkey.UserId, Cost = (decimal?)0.25m });
    }

    [Fact]
    public async Task Only_a_typed_meal_that_was_saved_can_be_read_again()
    {
        var evaluator = new CountingEvaluator(CottageCheese);
        using var app = EvalApp(evaluator);
        var admin = await AdminTests.UnlockedDevAsync(app);
        var token = await AppFactory.TokenAsync(admin, "/admin/ai/eval");
        foreach (var id in new[] { (await RunAsync(saved: false)).Id, (await RunAsync(photo: true)).Id })
        {
            (await admin.GetStringAsync($"/admin/parses/{id}")).Should().NotContain("Read again");
            (await AppFactory.PostAsync(admin, $"/admin/parses/{id}/again", token, [])).StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await admin.GetAsync($"/admin/parses/{id}/again")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        }

        var saved = await RunAsync();
        var (guest, guestToken) = await app.SignedInClientAsync();
        (await AppFactory.PostAsync(guest, $"/admin/parses/{saved.Id}/again", guestToken, [])).StatusCode.Should().NotBe(HttpStatusCode.OK);
        evaluator.Runs.Should().Be(0);

        using var keyless = new AppFactory(fixture, services: s => s.AddScoped<IParseEvaluator>(_ => evaluator));
        var other = await AdminTests.UnlockedDevAsync(keyless);
        (await other.GetStringAsync($"/admin/parses/{saved.Id}")).Should().NotContain("Read again", "there is no model to read it with");
        (await AppFactory.PostAsync(other, $"/admin/parses/{saved.Id}/again", await AppFactory.TokenAsync(other, "/admin/ai/eval"), [])).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        evaluator.Runs.Should().Be(0);
    }

    private static async Task UntilAsync(Func<Task<bool>> done)
    {
        for (var deadline = DateTime.UtcNow.AddSeconds(10); !await done() && DateTime.UtcNow < deadline;)
        {
            await Task.Delay(50);
        }
    }

    [Fact]
    public async Task Without_a_key_nothing_runs()
    {
        var evaluator = new HeldEvaluator();
        using var app = new AppFactory(fixture, services: s => s.AddScoped<IParseEvaluator>(_ => evaluator));
        var admin = await AdminTests.UnlockedDevAsync(app);
        var token = await AppFactory.TokenAsync(admin, "/admin/ai/eval");
        (await AppFactory.PostAsync(admin, "/admin/ai/eval", token, new() { ["limit"] = "5" })).StatusCode.Should().Be(HttpStatusCode.BadRequest, "no key is set");
        evaluator.Last.Should().BeNull();
    }

    [Fact]
    public void Every_admin_route_has_the_admin_policy_and_only_admin_controllers_take_admin_services()
    {
        using var app = new AppFactory(fixture);
        var endpoints = app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
        var admin = endpoints.Where(e => e.RoutePattern.RawText?.TrimStart('/').StartsWith("admin", StringComparison.OrdinalIgnoreCase) == true).ToList();
        admin.Should().NotBeEmpty();
        foreach (var e in admin)
        {
            var policies = e.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(a => a.Policy).ToList();
            policies.Should().Contain(p => p == AdminPolicy.Name || p == AdminPolicy.Unlock, e.RoutePattern.RawText);
            e.Metadata.GetMetadata<IAllowAnonymous>().Should().BeNull(e.RoutePattern.RawText);
        }

        admin.Where(e => e.Metadata.GetOrderedMetadata<IAuthorizeData>().All(a => a.Policy != AdminPolicy.Name))
            .Select(e => e.Metadata.GetMetadata<ControllerActionDescriptor>()!.ControllerTypeInfo.AsType())
            .Distinct().Should().Equal([typeof(AdminUnlockController)], "only the unlock itself may go without an unlock");

        // FeedbackAdmin, LabelScanReport, PeopleAdmin, SwapAdmin and UsageAdmin read every account's data; AiAdmin and EvalJobs change shared settings and spend credit.
        Type[] adminServices = [typeof(FeedbackAdmin), typeof(LabelScanReport), typeof(PeopleAdmin), typeof(UsageAdmin), typeof(SystemAdmin), typeof(FoodAdmin), typeof(SwapAdmin), typeof(AiAdmin), typeof(EvalJobs), typeof(IParseEvaluator)];
        var controllers = endpoints.Select(e => e.Metadata.GetMetadata<ControllerActionDescriptor>()?.ControllerTypeInfo.AsType()).OfType<Type>().Distinct();
        foreach (var controller in controllers)
        {
            var takes = controller.GetConstructors().SelectMany(c => c.GetParameters()).Select(p => p.ParameterType);
            if (takes.Intersect(adminServices).Any())
            {
                controller.Name.Should().StartWith("Admin");
                controller.GetCustomAttributes<AuthorizeAttribute>().Select(a => a.Policy).Should().Contain(AdminPolicy.Name, controller.Name);
            }
        }
    }
}
