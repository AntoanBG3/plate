using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Core.Text;

namespace Plate.Web.Integrations;

/// <summary>
/// Reads a nutrition label photo with an OpenRouter vision model and strict structured output (SPEC 6.6). The model
/// transcribes, apart from the food's category; LabelValues.Normalize does the arithmetic.
/// </summary>
public class OpenRouterLabelReader(HttpClient http, OpenRouterModels catalog, ILogger<OpenRouterLabelReader> log)
{
    /// <summary>Per attempt; settable so tests don't wait 20 seconds.</summary>
    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(20);
    internal static readonly LocalText Unreadable = new LocalText("Couldn't read the label. Enter the values by hand.");

    private const string Instructions = """
        You read the nutrition table on a food package from a photo, for a calorie tracker. Transcribe; never calculate,
        convert or estimate a number.

        - Use the column per 100 g, or per 100 ml for drinks. Only if the label has neither, use the per-serving column
          and give the serving weight in grams in serving_grams. basis says which column you used.
        - serving_grams: the portion weight when it is printed (for example "1 порция = 30 g"), else null.
        - A value that isn't printed or can't be read clearly is null. Never guess.
        - Read decimal commas as decimals ("12,5" is 12.5). "<0,5" or "<0.1" is the number after "<".
        - energy_kj and energy_kcal are the two energy figures; either may be missing.
        - Labels are usually Bulgarian: Енергийна стойност (energy), Мазнини (fat), от които наситени мастни киселини
          (saturated_fat), Въглехидрати (carbs), от които захари (sugars: NOT carbs, ignore), Фибри or Хранителни
          влакна (fiber), Белтъчини (protein), Сол (salt, ignore). Other EU languages use the same rows.
        - name and brand only when printed in one of the photos, as written; otherwise null.
        - Up to three photos show the same package: the nutrition table and other sides of it. Use them together:
          take each value from the photo that prints it clearly. If two photos print different numbers for the same
          row, use the earlier photo's.
        - is_label is false only when no photo shows a nutrition table.
        - category is the only thing you judge instead of copying: what kind of food the product is, from its name,
          ingredients and packaging. What it is decides first (drinks, sweets_and_snacks, sauces_and_spices, dishes), and
          only then its main ingredient: a bean soup is dishes, not legumes. Milk drinks are dairy_and_eggs; juices and
          plant milks are drinks; butter is fats_and_oils; potatoes, olives and pickles are vegetables; savory pastries
          are bread_and_grains; crisps, ice cream and honey are sweets_and_snacks; lyutenitsa is sauces_and_spices.
          Use "none" when the photos don't show what the product is, or when nothing fits. Never guess it from the
          numbers alone.
        """;

    /// <summary>The categories by the names the model answers with ("dairy_and_eggs").</summary>
    private static readonly Dictionary<string, FoodCategory> Categories =
        Enum.GetValues<FoodCategory>().ToDictionary(c => JsonNamingPolicy.SnakeCaseLower.ConvertName(c.ToString()));

    private static readonly JsonObject Schema = WithCategories(JsonNode.Parse("""
        {
          "type": "object",
          "properties": {
            "is_label": { "type": "boolean" },
            "name": { "type": ["string", "null"] },
            "brand": { "type": ["string", "null"] },
            "basis": { "type": "string", "enum": ["per_100g", "per_100ml", "per_serving"] },
            "serving_grams": { "type": ["number", "null"] },
            "energy_kcal": { "type": ["number", "null"] },
            "energy_kj": { "type": ["number", "null"] },
            "protein": { "type": ["number", "null"] },
            "carbs": { "type": ["number", "null"] },
            "fat": { "type": ["number", "null"] },
            "saturated_fat": { "type": ["number", "null"] },
            "fiber": { "type": ["number", "null"] },
            "category": { "type": "string" }
          },
          "required": ["is_label", "name", "brand", "basis", "serving_grams", "energy_kcal", "energy_kj", "protein", "carbs", "fat", "saturated_fat", "fiber", "category"],
          "additionalProperties": false
        }
        """)!.AsObject());

    private static JsonObject WithCategories(JsonObject schema)
    {
        schema["properties"]!["category"]!["enum"] = new JsonArray([.. Categories.Keys.Append("none").Select(name => JsonValue.Create(name))]);
        return schema;
    }

    /// <summary>The energy printed on the bundled sample label (tools/labels/sample-label.html).</summary>
    public const decimal SampleKcal = 250;

    /// <summary>Reads the bundled sample label: null when the model reads its energy right, otherwise what went wrong.</summary>
    public async Task<LocalText?> TestAsync(string apiKey, string model, CancellationToken ct, string? effort = null)
    {
        await using var stream = typeof(OpenRouterLabelReader).Assembly.GetManifestResourceStream("Plate.Web.Integrations.Assets.sample-label.jpg")
            ?? throw new InvalidOperationException("The sample label isn't embedded.");
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, ct);
        var result = await ReadAsync([new LabelImage(buffer.ToArray(), "image/jpeg")], apiKey, model, ct, effort);
        if (result.Reading is not { } reading)
        {
            return result.Error;
        }

        var kcal = LabelValues.Normalize(reading).Values?.Kcal;
        return kcal == SampleKcal
            ? null
            : new LocalText("The model misread the sample label (read {0} kcal, expected {1}).", kcal?.ToString(CultureInfo.InvariantCulture) ?? "nothing", SampleKcal);
    }

    public async Task<LabelReadResult> ReadAsync(IReadOnlyList<LabelImage> images, string apiKey, string model, CancellationToken ct, string? effort = null)
    {
        JsonObject? body = null;
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(AttemptTimeout);
            var call = new AiAttempt(log, "label", model, attempt);
            try
            {
                body ??= await BodyAsync(images, model, effort, timeout.Token);
                using var request = new HttpRequestMessage(HttpMethod.Post, "chat/completions") { Content = JsonContent.Create(body) };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                using var response = await http.SendAsync(request, timeout.Token);
                call.Answered(response.StatusCode);
                if ((int)response.StatusCode >= 500 && attempt == 1)
                {
                    call.Retrying(AiAttempt.ErrorStatus);
                    continue;
                }

                if (!response.IsSuccessStatusCode)
                {
                    call.Failed(AiAttempt.ErrorStatus);
                    log.LogWarning("OpenRouter returned {Status} for {Model} reading a label: {Body}", (int)response.StatusCode, model, OpenRouterChat.Truncate(await response.Content.ReadAsStringAsync(timeout.Token)));
                    return LabelReadResult.Failed(Unreadable, model);
                }

                var result = Read(await response.Content.ReadFromJsonAsync<JsonNode>(timeout.Token), model);
                if (result.Reading is null)
                {
                    call.Failed(AiAttempt.Unreadable);
                }

                return result;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // A timeout is not retried: the user is waiting with the form open (SPEC 6.6).
                call.Failed(AiAttempt.TimedOut);
                return LabelReadResult.Failed(Unreadable, model);
            }
            catch (HttpRequestException ex)
            {
                log.LogWarning(ex, "OpenRouter request failed reading a label");
                if (attempt == 2)
                {
                    call.Failed(AiAttempt.Reason(ex));
                    return LabelReadResult.Failed(Unreadable, model);
                }

                call.Retrying(AiAttempt.Reason(ex));
            }
            catch (System.Text.Json.JsonException ex)
            {
                log.LogWarning(ex, "OpenRouter sent an unreadable answer reading a label");
                call.Failed(AiAttempt.Unreadable);
                return LabelReadResult.Failed(Unreadable, model);
            }
            catch (Exception ex) when (call.Unhandled(ex, ct))
            {
                throw;
            }
        }

        return LabelReadResult.Failed(Unreadable, model);
    }

    private async Task<JsonObject> BodyAsync(IReadOnlyList<LabelImage> images, string model, string? effort, CancellationToken ct)
    {
        var info = await catalog.FindAsync(model, ct);
        var content = new JsonArray(new JsonObject
        {
            ["type"] = "text",
            ["text"] = images.Count == 1
                ? "Read this nutrition label."
                : $"These {images.Count} photos show the same package. Read its nutrition label, using every photo.",
        });
        foreach (var image in images)
        {
            content.Add(new JsonObject
            {
                ["type"] = "image_url",
                ["image_url"] = new JsonObject { ["url"] = $"data:{image.ContentType};base64,{Convert.ToBase64String(image.Bytes)}" },
            });
        }

        return OpenRouterChat.Body(model, info, Instructions, content, "nutrition_label", Schema, 0, effort);
    }

    internal static LabelReadResult Read(JsonNode? response, string model)
    {
        var json = OpenRouterChat.Content(response);
        try
        {
            if (string.IsNullOrWhiteSpace(json) || JsonNode.Parse(json) is not JsonObject o || o["is_label"] is not JsonValue isLabel)
            {
                return LabelReadResult.Failed(Unreadable, model, json);
            }

            var basis = Str(o["basis"]) switch
            {
                "per_100ml" => LabelBasis.Per100ml,
                "per_serving" => LabelBasis.PerServing,
                _ => LabelBasis.Per100g,
            };
            return new LabelReadResult(
                new LabelReading(isLabel.GetValue<bool>(), Str(o["name"]), Str(o["brand"]), basis, Num(o["serving_grams"]),
                    Num(o["energy_kcal"]), Num(o["energy_kj"]), Num(o["protein"]), Num(o["carbs"]), Num(o["fat"]), Num(o["saturated_fat"]), Num(o["fiber"]),
                    Str(o["category"]) is { } category && Categories.TryGetValue(category, out var known) ? known : null),
                json, null, model);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or FormatException)
        {
            return LabelReadResult.Failed(Unreadable, model, json);
        }
    }

    private static decimal? Num(JsonNode? node) => node is JsonValue v && v.TryGetValue<decimal>(out var d) ? d : null;

    private static string? Str(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s : null;
}

/// <summary>The label model when a key is set and it isn't off; otherwise label photos are hidden (SPEC 6.6).</summary>
public class SwitchingLabelReader(OpenRouterSettings settings, IServiceProvider services) : ILabelReader
{
    public async Task<bool> IsAvailableAsync(CancellationToken ct) =>
        await settings.GetModelAsync(AiTask.Label, ct) != AiTasks.Off && await settings.GetKeyAsync(ct) is not null;

    public async Task<LabelReadResult> ReadAsync(IReadOnlyList<LabelImage> images, CancellationToken ct)
    {
        var model = await settings.GetModelAsync(AiTask.Label, ct);
        if (model == AiTasks.Off || await settings.GetKeyAsync(ct) is not { } key)
        {
            // Named after the configured model, so the scan isn't grouped under a blank one (SPEC 11 accuracy).
            return LabelReadResult.Failed(OpenRouterLabelReader.Unreadable, model);
        }

        return await services.GetRequiredService<OpenRouterLabelReader>().ReadAsync(images, key, model, ct, await settings.GetEffortAsync(AiTask.Label, ct));
    }
}
