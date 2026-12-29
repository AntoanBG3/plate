using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Plate.Core.Nutrition;
using Plate.Core.Text;

namespace Plate.Web.Integrations;

/// <summary>
/// Reads the foods on a photo of a meal with an OpenRouter vision model (SPEC 6.10). It answers in the food parser's
/// schema, so the matcher and Check foods treat a photo like typed text. The photo is never stored or logged.
/// </summary>
public class OpenRouterMealPhotoReader(HttpClient http, OpenRouterModels catalog, ILogger<OpenRouterMealPhotoReader> log)
{
    /// <summary>Per attempt; settable so tests don't wait.</summary>
    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(25);

    internal static readonly LocalText Unreadable = new LocalText("Couldn't read the photo. Try again or describe the meal in words.");
    internal static readonly LocalText NoFood = new LocalText("Couldn't find food in that photo. Try another one or describe the meal in words.");

    private const string Instructions = """
        You look at a photo of a meal and turn it into a list of foods with portion sizes, for a calorie tracker.
        Return one item per distinct food. A mixed dish is one item under its own name (moussaka, shopska salad, pizza,
        a sandwich), not its ingredients; foods that lie side by side on a plate are one item each. Include bread, sauces,
        toppings and drinks you can see. Never list a food you can't see, and don't guess what is hidden.
        When the photo shows food for several people, list only the plate nearest the camera and say so in assumption.
        A photo with no food or drink, or only a menu or a label, gives an empty list.
        The user may add a note. What it says about a food, an amount or how it was cooked wins over the photo, and a food
        named only in the note is included too. "Half of it" means half of the amounts you see.
        - nameEn: a plain English name as a nutrition database would list it, e.g. "chicken breast, grilled", "white rice".
          Name only what you can tell apart; when you can't tell, use the plainer name ("white fish", "meat stew").
        - nameOriginal: the food's everyday name in the language given below, without an amount. Keep a brand you can read.
        - grams: the edible weight you see, without bones, peel or packaging. Judge it by the plate (a dinner plate is about
          26 cm across), cutlery, a hand or a package beside it, and by how high the food is piled.
        - amountGiven and gramsStated: true only when the note gives this food's weight or volume; otherwise false.
        - count and countUnit: for foods that come as single pieces (eggs, fruit, kebapcheta, slices), how many you see and
          "piece"; otherwise both null.
        - state: "raw" or "cooked" as the food looks for meat, fish, rice, pasta, grains and legumes; otherwise "na".
        - preparation: how it looks cooked, in the language given below ("на скара", "fried"), or null when you can't tell.
        - assumption: a short note on what you were unsure of, or null.
        - liquid: true for a drink or soup, so grams is its volume in ml; false for solid food.
        - kcalPer100g, proteinPer100g, carbsPer100g, fatPer100g: standard nutrition database values for that food as
          cooked, including the fat it was visibly fried in.
        - fiberPer100g, saturatedFatPer100g: the same, or null when you don't know them.
        """;

    /// <summary>
    /// Sends the bundled label photo: null when the model answers with a list at all. A label isn't a meal, so the list
    /// itself isn't judged; this shows that the key works and the model takes photos and the schema.
    /// </summary>
    public async Task<LocalText?> TestAsync(string apiKey, string model, CancellationToken ct, string? effort = null)
    {
        await using var stream = typeof(OpenRouterMealPhotoReader).Assembly.GetManifestResourceStream("Plate.Web.Integrations.Assets.sample-label.jpg")
            ?? throw new InvalidOperationException("The sample photo isn't embedded.");
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, ct);
        var result = await ReadAsync(new LabelImage(buffer.ToArray(), "image/jpeg"), null, apiKey, model, ct, effort);
        return result.Items.Count > 0 || result.Error == NoFood ? null : result.Error;
    }

    /// <summary>One retry on a server error or a dropped connection; a timeout isn't retried, as the user is waiting.</summary>
    public async Task<FoodParseResult> ReadAsync(LabelImage photo, string? note, string apiKey, string model, CancellationToken ct, string? effort = null)
    {
        JsonObject? body = null;
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(AttemptTimeout);
            var call = new AiAttempt(log, "photo", model, attempt);
            try
            {
                body ??= await BodyAsync(photo, note, model, effort, timeout.Token);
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
                    log.LogWarning("OpenRouter returned {Status} for {Model} reading a meal photo: {Body}", (int)response.StatusCode, model, OpenRouterChat.Truncate(await response.Content.ReadAsStringAsync(timeout.Token)));
                    return Failed(Unreadable, model);
                }

                var answer = await response.Content.ReadFromJsonAsync<JsonNode>(timeout.Token);
                if (!OpenRouterFoodParser.HasItems(answer))
                {
                    call.Failed(AiAttempt.Unreadable);
                    return Failed(Unreadable, model);
                }

                return Read(answer, model);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                call.Failed(AiAttempt.TimedOut);
                return Failed(Unreadable, model);
            }
            catch (HttpRequestException ex)
            {
                log.LogWarning(ex, "OpenRouter request failed reading a meal photo");
                if (attempt == 2)
                {
                    call.Failed(AiAttempt.Reason(ex));
                    return Failed(Unreadable, model);
                }

                call.Retrying(AiAttempt.Reason(ex));
            }
            catch (JsonException ex)
            {
                log.LogWarning(ex, "OpenRouter sent an unreadable answer reading a meal photo");
                call.Failed(AiAttempt.Unreadable);
                return Failed(Unreadable, model);
            }
            catch (Exception ex) when (call.Unhandled(ex, ct))
            {
                throw;
            }
        }

        return Failed(Unreadable, model);
    }

    /// <summary>
    /// The parser's reading of the same schema. The amounts come from the photo, so they count as given: the account's
    /// last amount must not replace what is on the plate (SPEC 5.10). They are still estimates, which Check foods marks.
    /// </summary>
    internal static FoodParseResult Read(JsonNode? answer, string model)
    {
        var result = OpenRouterFoodParser.Read(answer, model);
        return result.Items.Count == 0
            ? Failed(NoFood, model)
            : result with { Items = result.Items.Select(i => i with { AmountGiven = true }).ToList() };
    }

    private static FoodParseResult Failed(LocalText error, string model) => new([], error, model);

    private async Task<JsonObject> BodyAsync(LabelImage photo, string? note, string model, string? effort, CancellationToken ct)
    {
        var info = await catalog.FindAsync(model, ct);
        var content = new JsonArray(
            new JsonObject { ["type"] = "text", ["text"] = "What is on this photo?" + (note is null ? "" : $" The user's note: {note}") },
            new JsonObject
            {
                ["type"] = "image_url",
                ["image_url"] = new JsonObject { ["url"] = $"data:{photo.ContentType};base64,{Convert.ToBase64String(photo.Bytes)}" },
            });
        var language = Features.Localization.Localizer.IsBulgarian
            ? "Write nameOriginal and preparation in Bulgarian. "
            : "Write nameOriginal and preparation in English. ";
        return OpenRouterChat.Body(model, info, Instructions + language + OpenRouterFoodParser.AssumptionLanguage(), content, "food_items", OpenRouterFoodParser.Schema, 0.2, effort);
    }
}

/// <summary>The meal photo model when a key is set and it isn't off; otherwise the button is hidden (SPEC 6.10).</summary>
public class SwitchingMealPhotoReader(OpenRouterSettings settings, IServiceProvider services) : IMealPhotoReader
{
    public async Task<bool> IsAvailableAsync(CancellationToken ct) =>
        await settings.GetModelAsync(AiTask.Photo, ct) != AiTasks.Off && await settings.GetKeyAsync(ct) is not null;

    public async Task<FoodParseResult> ReadAsync(LabelImage photo, string? note, CancellationToken ct)
    {
        var model = await settings.GetModelAsync(AiTask.Photo, ct);
        return model == AiTasks.Off || await settings.GetKeyAsync(ct) is not { } key
            ? new FoodParseResult([], OpenRouterMealPhotoReader.Unreadable, model)
            : await services.GetRequiredService<OpenRouterMealPhotoReader>().ReadAsync(photo, note, key, model, ct, await settings.GetEffortAsync(AiTask.Photo, ct));
    }
}
