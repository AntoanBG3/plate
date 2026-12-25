using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Plate.Core.Domain;
using Plate.Web.Cli;
using Plate.Web.Integrations;

namespace Plate.Web.Tests;

public class WarmNamesTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private sealed class DynamicNamerHandler(Func<HttpRequestMessage, JsonObject, HttpResponseMessage> handle) : HttpMessageHandler
    {
        public int PostCount;
        public List<string> SystemPrompts { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"data":[]}""", Encoding.UTF8, "application/json"),
                };
            }

            Interlocked.Increment(ref PostCount);
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!.AsObject();
            var sys = body["messages"]![0]!["content"]!.GetValue<string>();
            lock (SystemPrompts)
            {
                SystemPrompts.Add(sys);
            }

            return handle(request, body);
        }
    }

    private static HttpResponseMessage OkNames(JsonObject requestBody, decimal cost = 0.0005m)
    {
        var items = JsonNode.Parse(requestBody["messages"]![1]!["content"]!.GetValue<string>())!.AsArray();
        var lang = requestBody["messages"]![0]!["content"]!.GetValue<string>().Contains("Language: Bulgarian.") ? "bg" : "en";
        var names = new JsonArray();
        foreach (var item in items)
        {
            var idx = item!["index"]!.GetValue<int>();
            var dbName = item["databaseName"]!.GetValue<string>();
            var shortName = lang == "bg" ? "Пилешко филе" : "Chicken breast";
            var status = dbName.Contains("raw", StringComparison.OrdinalIgnoreCase) || dbName.Contains("суров", StringComparison.OrdinalIgnoreCase)
                ? (lang == "bg" ? "сурово" : "raw")
                : null;
            names.Add(new JsonObject { ["index"] = idx, ["name"] = shortName, ["status"] = status });
        }

        var response = new JsonObject
        {
            ["choices"] = new JsonArray(new JsonObject
            {
                ["message"] = new JsonObject
                {
                    ["role"] = "assistant",
                    ["content"] = new JsonObject { ["names"] = names }.ToJsonString(),
                },
            }),
            ["usage"] = new JsonObject
            {
                ["prompt_tokens"] = 400,
                ["completion_tokens"] = 120,
                ["cost"] = cost,
            },
        };
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(response.ToJsonString(), Encoding.UTF8, "application/json"),
        };
    }

    [Fact]
    public async Task Warm_names_caches_shared_foods_skips_private_and_short_and_is_resumable()
    {
        var handler = new DynamicNamerHandler((_, body) => OkNames(body));
        await using var app = new AppFactory(fixture,
            settings: new Dictionary<string, string?> { ["OpenRouter:ApiKey"] = "sk-or-v1-test-0123456789abcdef" },
            services: s =>
            {
                s.AddHttpClient<OpenRouterModels>().ConfigurePrimaryHttpMessageHandler(() => handler);
                s.AddHttpClient<OpenRouterFoodNamer>().ConfigurePrimaryHttpMessageHandler(() => handler);
            });

        // Boot the host first so startup food seeding finishes before we isolate this test's foods.
        var services = app.Services;
        var userId = await fixture.CreateUserAsync();
        await using (var db = fixture.CreateContext(null))
        {
            await db.FoodShortNames.ExecuteDeleteAsync();
            await db.FoodItems.IgnoreQueryFilters().ExecuteDeleteAsync();
            db.FoodItems.AddRange(
                new FoodItem
                {
                    Name = "Chicken, broilers or fryers, breast, skinless, boneless, meat only, raw",
                    NameBg = "Пилешко филе, без кожа и кост, сурово",
                    KcalPer100g = 120, ProteinPer100g = 22.5m, CarbsPer100g = 0, FatPer100g = 2.6m,
                    Source = FoodSource.Usda,
                },
                new FoodItem
                {
                    Name = "Honey",
                    NameBg = "Мед",
                    KcalPer100g = 304, ProteinPer100g = 0.3m, CarbsPer100g = 82.4m, FatPer100g = 0,
                    Source = FoodSource.Usda,
                },
                new FoodItem
                {
                    OwnerUserId = userId,
                    Name = "Private long custom dish, homemade, roasted, extra spiced",
                    KcalPer100g = 200, ProteinPer100g = 15, CarbsPer100g = 20, FatPer100g = 6,
                    Source = FoodSource.Manual,
                });
            await db.SaveChangesAsync();
        }

        // 1. Dry run reports 1 pending per language and makes zero POSTs.
        var dryOut = new StringWriter();
        (await AdminCommand.RunAsync(services, ["admin", "warm-names", "--dry-run"], dryOut)).Should().Be(0);
        dryOut.ToString().Should().Contain("en: 1, bg: 1");
        handler.PostCount.Should().Be(0);

        // 2. Real run warms both EN and BG, records cost and audit, and saves only the long shared food.
        var runOut = new StringWriter();
        (await AdminCommand.RunAsync(services, ["admin", "warm-names", "--batch", "10", "--concurrency", "2"], runOut)).Should().Be(0);
        runOut.ToString().Should().Contain("cached 2, rejected 0, failed batches 0/2").And.Contain("$0.0010");
        handler.PostCount.Should().Be(2);
        handler.SystemPrompts.Should().Contain(p => p.Contains("Language: English."));
        handler.SystemPrompts.Should().Contain(p => p.Contains("Language: Bulgarian."));

        await using (var db = fixture.CreateContext(null))
        {
            var rows = await db.FoodShortNames.OrderBy(r => r.Language).ToListAsync();
            rows.Should().HaveCount(2);
            rows[0].Language.Should().Be("bg");
            rows[0].ShortName.Should().Be("Пилешко филе");
            rows[0].Status.Should().Be("сурово");
            rows[1].Language.Should().Be("en");
            rows[1].ShortName.Should().Be("Chicken breast");
            rows[1].Status.Should().Be("raw");

            var audit = await db.AdminAudit.OrderByDescending(a => a.Id).FirstAsync();
            audit.Action.Should().Be("warm-names");
        }

        // 3. Re-running finds 0 pending and makes zero additional HTTP calls (resumable).
        var secondOut = new StringWriter();
        (await AdminCommand.RunAsync(app.Services, ["admin", "warm-names"], secondOut)).Should().Be(0);
        secondOut.ToString().Should().Contain("en: 0, bg: 0");
        handler.PostCount.Should().Be(2);
    }

    [Fact]
    public async Task Warm_names_retries_once_after_transient_batch_failure()
    {
        var attempts = 0;
        var handler = new DynamicNamerHandler((_, body) =>
        {
            if (Interlocked.Increment(ref attempts) == 1)
            {
                return new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            }

            return OkNames(body, cost: 0.0002m);
        });
        await using var app = new AppFactory(fixture,
            settings: new Dictionary<string, string?> { ["OpenRouter:ApiKey"] = "sk-or-v1-test-0123456789abcdef" },
            services: s =>
            {
                s.AddHttpClient<OpenRouterModels>().ConfigurePrimaryHttpMessageHandler(() => handler);
                s.AddHttpClient<OpenRouterFoodNamer>().ConfigurePrimaryHttpMessageHandler(() => handler);
            });

        var services = app.Services;
        await using (var db = fixture.CreateContext(null))
        {
            await db.FoodShortNames.ExecuteDeleteAsync();
            await db.FoodItems.IgnoreQueryFilters().ExecuteDeleteAsync();
            db.FoodItems.Add(new FoodItem
            {
                Name = "Chicken, broilers or fryers, breast, skinless, boneless, meat only, raw",
                KcalPer100g = 120, ProteinPer100g = 22.5m, CarbsPer100g = 0, FatPer100g = 2.6m,
                Source = FoodSource.Usda,
            });
            await db.SaveChangesAsync();
        }

        var output = new StringWriter();
        (await AdminCommand.RunAsync(services, ["admin", "warm-names", "--lang", "en"], output)).Should().Be(0);
        attempts.Should().Be(2);
        output.ToString().Should().Contain("cached 1, rejected 0, failed batches 0/1");
    }

    [Fact]
    public async Task Warm_names_rejects_invalid_options()
    {
        await using var app = new AppFactory(fixture);
        (await AdminCommand.RunAsync(app.Services, ["admin", "warm-names", "--lang", "fr"], new StringWriter())).Should().Be(2);
        (await AdminCommand.RunAsync(app.Services, ["admin", "warm-names", "--batch", "0", "--dry-run"], new StringWriter())).Should().Be(2);
        (await AdminCommand.RunAsync(app.Services, ["admin", "warm-names", "--concurrency", "99", "--dry-run"], new StringWriter())).Should().Be(2);
    }
}
