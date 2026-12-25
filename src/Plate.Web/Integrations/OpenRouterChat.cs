using System.Text.Json;
using System.Text.Json.Nodes;

namespace Plate.Web.Integrations;

/// <summary>Shared OpenRouter chat request/response helpers across the structured-output clients.</summary>
internal static class OpenRouterChat
{
    // Cyrillic as itself, not \u escapes: fewer tokens and easier for the model to read.
    public static readonly JsonSerializerOptions Readable = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// require_parameters makes OpenRouter use only providers that honour every parameter sent, so temperature and
    /// reasoning effort are sent only when the catalog says the model takes them.
    /// </summary>
    public static JsonObject Body(string model, OpenRouterModel? info, string system, JsonNode userContent, string schemaName, JsonObject schema, double temperature, string? effort) =>
        Body(model, info, new JsonArray(
            new JsonObject { ["role"] = "system", ["content"] = system },
            new JsonObject { ["role"] = "user", ["content"] = userContent }), schemaName, schema, temperature, effort);

    public static JsonObject Body(string model, OpenRouterModel? info, JsonArray messages, string schemaName, JsonObject schema, double temperature, string? effort)
    {
        var body = new JsonObject
        {
            ["model"] = model,
            ["messages"] = messages,
            ["response_format"] = new JsonObject
            {
                ["type"] = "json_schema",
                ["json_schema"] = new JsonObject { ["name"] = schemaName, ["strict"] = true, ["schema"] = schema.DeepClone() },
            },
            ["provider"] = new JsonObject { ["require_parameters"] = true },
        };
        if (info?.SupportsTemperature == true)
        {
            body["temperature"] = temperature;
        }

        if (info?.EffortFor(effort) is { } chosen)
        {
            body["reasoning"] = new JsonObject { ["effort"] = chosen };
        }

        return body;
    }

    public static string? Content(JsonNode? response) =>
        response?["choices"]?[0]?["message"]?["content"] is JsonValue content && content.TryGetValue<string>(out var c) ? c : null;

    public static JsonNode? ContentJson(JsonNode? response)
    {
        var json = Content(response);
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string Truncate(string s) => s.Length > 500 ? s[..500] : s;
}
