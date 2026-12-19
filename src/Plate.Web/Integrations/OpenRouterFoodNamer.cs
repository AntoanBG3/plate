using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Plate.Core.Nutrition;

namespace Plate.Web.Integrations;

public record NameBatchResult(
    IReadOnlyList<FoodName?>? Names,
    int InputTokens,
    int OutputTokens,
    decimal? Cost,
    bool Failed);

/// <summary>
/// Writes a short everyday name and a status for each matched food from its database name, with the parser's model
/// (SPEC 6.1). USDA names run long ("Chicken, broiler or fryers, breast, skinless, boneless, meat only, raw"); the entry
/// gets "Chicken breast, skinless" with the status "raw" beside it. One call per parse, no retry: on any failure the
/// database name stands.
/// </summary>
public class OpenRouterFoodNamer(HttpClient http, OpenRouterModels catalog, ILogger<OpenRouterFoodNamer> log)
{
    /// <summary>Default per call; settable so tests don't wait 5 seconds.</summary>
    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(5);

    private const string Instructions = """
        You shorten nutrition database food names into names a person would write in a food diary.
        For each item you get the database name, and sometimes its English name for reference, plus what the user typed.
        Write both in the language given below.
        - name: 2 to 6 words, at most 60 characters. Keep what identifies the food and its nutrition: the food, the cut
          or part, skin, fat level. Leave out how it was prepared; that goes in status. Drop what a person wouldn't say:
          "broiler or fryers", "meat only", "boneless", "enriched", "regular", USDA codes.
        - status: how the food is, in one or two lowercase words, as the database name says: raw, cooked, boiled, grilled,
          fried, baked, roasted, steamed, dried, canned, frozen, smoked, pickled, processed. Null when the database name
          says none of these. In Bulgarian the status agrees with the name in gender and number: "Ориз": варен,
          "Паста": варена, "Пилешко филе": варено, "Пилешки гърди": сурови.
        - Never add anything the database name doesn't say. The user's text is only context: if it says "grilled" but
          the database name says "braised", the status is braised.
        - No amounts or weights.
        Return one entry per item, with the item's index.
        """;

    private static readonly JsonObject Schema = JsonNode.Parse("""
        {
          "type": "object",
          "properties": {
            "names": {
              "type": "array",
              "items": {
                "type": "object",
                "properties": {
                  "index": { "type": "integer" },
                  "name": { "type": "string" },
                  "status": { "type": ["string", "null"] }
                },
                "required": ["index", "name", "status"],
                "additionalProperties": false
              }
            }
          },
          "required": ["names"],
          "additionalProperties": false
        }
        """)!.AsObject();

    // Cyrillic as itself, not \u escapes: fewer tokens and easier for the model to read.
    private static readonly JsonSerializerOptions Readable = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public async Task<IReadOnlyList<FoodName?>?> NameAsync(IReadOnlyList<NameRequest> items, string apiKey, string model, CancellationToken ct, string? effort = null) =>
        (await NameBatchAsync(items, apiKey, model, ct, effort)).Names;

    public async Task<NameBatchResult> NameBatchAsync(
        IReadOnlyList<NameRequest> items,
        string apiKey,
        string model,
        CancellationToken ct,
        string? effort = null,
        string? language = null,
        TimeSpan? timeout = null)
    {
        if (items.Count == 0)
        {
            return new NameBatchResult([], 0, 0, null, false);
        }

        var effectiveTimeout = timeout ?? AttemptTimeout;
        var clock = Stopwatch.StartNew();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(effectiveTimeout);
        var call = new AiAttempt(log, "namer", model);
        try
        {
            var body = await BodyAsync(items, model, effort, language, cts.Token);
            using var request = new HttpRequestMessage(HttpMethod.Post, "chat/completions") { Content = JsonContent.Create(body) };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            using var response = await http.SendAsync(request, cts.Token);
            call.Answered(response.StatusCode);
            if (!response.IsSuccessStatusCode)
            {
                call.Failed(AiAttempt.ErrorStatus);
                log.LogWarning("Food namer: OpenRouter returned {Status} for {Model}", (int)response.StatusCode, model);
                return new NameBatchResult(null, 0, 0, null, true);
            }

            var node = await response.Content.ReadFromJsonAsync<JsonNode>(cts.Token);
            var usage = node?["usage"] as JsonObject;
            var inputTokens = Int(usage?["prompt_tokens"]) ?? 0;
            var outputTokens = Int(usage?["completion_tokens"]) ?? 0;
            var cost = usage?["cost"] is JsonValue c && c.TryGetValue<decimal>(out var usd) ? usd : (decimal?)null;
            log.LogInformation("Food namer {Model} named {Count} items in {Ms} ms, {Input} input and {Output} output tokens, ${Cost}",
                model, items.Count, clock.ElapsedMilliseconds, inputTokens, outputTokens, cost);
            var names = Read(node, items.Count);
            if (names is null)
            {
                call.Failed(AiAttempt.Unreadable);
            }

            return new NameBatchResult(names, inputTokens, outputTokens, cost, names is null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            log.LogWarning("Food namer: {Model} took longer than {Seconds} s", model, effectiveTimeout.TotalSeconds);
            call.Failed(AiAttempt.TimedOut);
            return new NameBatchResult(null, 0, 0, null, true);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            log.LogWarning(ex, "Food namer request failed");
            call.Failed(ex is HttpRequestException http ? AiAttempt.Reason(http) : AiAttempt.Unreadable);
            return new NameBatchResult(null, 0, 0, null, true);
        }
        catch (Exception ex) when (call.Unhandled(ex, ct))
        {
            throw;
        }
    }

    private async Task<JsonObject> BodyAsync(IReadOnlyList<NameRequest> items, string model, string? effort, string? language, CancellationToken ct)
    {
        var languageName = language switch
        {
            "bg" => "Bulgarian",
            "en" => "English",
            _ => Features.Localization.Localizer.IsBulgarian ? "Bulgarian" : "English",
        };
        var list = new JsonArray(items.Select((item, n) => (JsonNode)new JsonObject
        {
            ["index"] = n,
            ["databaseName"] = item.DatabaseName,
            ["englishName"] = item.DatabaseNameEn,
            ["userTyped"] = item.Typed,
        }).ToArray());
        var info = await catalog.FindAsync(model, ct);
        var body = new JsonObject
        {
            ["model"] = model,
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = Instructions + $"Language: {languageName}." },
                new JsonObject { ["role"] = "user", ["content"] = list.ToJsonString(Readable) }),
            ["response_format"] = new JsonObject
            {
                ["type"] = "json_schema",
                ["json_schema"] = new JsonObject { ["name"] = "food_names", ["strict"] = true, ["schema"] = Schema.DeepClone() },
            },
            ["provider"] = new JsonObject { ["require_parameters"] = true },
        };
        if (info?.SupportsTemperature == true)
        {
            body["temperature"] = 0.2;
        }

        if (info?.EffortFor(effort) is { } chosen)
        {
            body["reasoning"] = new JsonObject { ["effort"] = chosen };
        }

        return body;
    }

    /// <summary>One answer per item in order; an index out of range or repeated is ignored. Null when nothing is readable.</summary>
    internal static IReadOnlyList<FoodName?>? Read(JsonNode? response, int count)
    {
        var json = response?["choices"]?[0]?["message"]?["content"] is JsonValue content && content.TryGetValue<string>(out var c) ? c : null;
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        JsonNode? parsed;
        try
        {
            parsed = JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }

        if (parsed?["names"] is not JsonArray names)
        {
            return null;
        }

        var result = new FoodName?[count];
        foreach (var node in names)
        {
            if (node?["index"] is JsonValue i && i.TryGetValue<int>(out var index) && index >= 0 && index < count && result[index] is null)
            {
                result[index] = new FoodName(Str(node["name"]), Str(node["status"]));
            }
        }

        return result;
    }

    private static string? Str(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static int? Int(JsonNode? node) => node is JsonValue v && v.TryGetValue<int>(out var n) ? n : null;
}
