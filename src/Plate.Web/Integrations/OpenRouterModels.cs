using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Plate.Core.Text;
using Microsoft.Extensions.Caching.Memory;

namespace Plate.Web.Integrations;

/// <summary>A model from OpenRouter's catalog: a chat model that can return structured JSON, a decision model, or a speech-to-text model.</summary>
/// <param name="Provider">The part of the catalog name before the colon, e.g. "Google".</param>
/// <param name="LowestEffort">The lowest reasoning effort the model accepts, or null when it has no effort setting.</param>
/// <param name="AcceptsImages">The model takes images as input, so it can read a label photo (SPEC 6.6).</param>
/// <param name="Rank">Place in OpenRouter's list by tokens processed last week, most used first; null when unknown.</param>
/// <param name="Created">When OpenRouter added the model; null when unknown.</param>
/// <param name="Expires">The day OpenRouter retires the model, when one is announced.</param>
/// <param name="Efforts">The reasoning efforts the model accepts, highest first ("none" left out when reasoning is mandatory); empty without an effort setting.</param>
/// <param name="AudioPerMinute">For a speech-to-text model billed by the length of the audio, its price per minute; null when it is billed per token.</param>
public record OpenRouterModel(
    string Id,
    string Provider,
    string Name,
    decimal PromptPerMillion,
    decimal CompletionPerMillion,
    bool SupportsTemperature,
    string? LowestEffort,
    bool AcceptsImages = false,
    int? Rank = null,
    DateTimeOffset? Created = null,
    DateOnly? Expires = null,
    IReadOnlyList<string>? Efforts = null,
    decimal? AudioPerMinute = null)
{
    /// <summary>
    /// The effort to send: the one picked for the task when this model accepts it, else the model's lowest (SPEC 6.1).
    /// A pick another model doesn't take is not sent, since OpenRouter would then skip every provider for the request.
    /// </summary>
    public string? EffortFor(string? picked) =>
        picked is not null && (Efforts ?? []).Contains(picked) ? picked : LowestEffort;

    public LocalText Price => AudioPerMinute is { } perMinute
        ? perMinute == 0 ? new LocalText("Free") : new LocalText("${0} per minute of audio", Money(perMinute))
        : PromptPerMillion == 0 && CompletionPerMillion == 0
        ? new LocalText("Free")
        : new LocalText("${0} in, ${1} out per million tokens", Money(PromptPerMillion), Money(CompletionPerMillion));

    /// <summary>Two significant decimals below a dollar or so: $2.50, $0.075, $0.0017.</summary>
    private static string Money(decimal d) =>
        d.ToString(d == 0 || d >= 0.1m ? "0.00" : d >= 0.01m ? "0.000" : "0.0000", CultureInfo.InvariantCulture);
}

/// <summary>
/// OpenRouter's public model lists, each cached for an hour: chat models (GET models, most used last week first),
/// narrowed to text models with structured outputs, decision models (GET models?output_modalities=decisions) and
/// speech-to-text models (GET models?output_modalities=transcription).
/// Once a list is loaded, an expired entry serves the last good list immediately while at most one background refresh
/// runs. A failed refresh reuses the last good list for three minutes. With no saved list, the result is null.
/// </summary>
public class OpenRouterModels(HttpClient http, IMemoryCache cache, ILogger<OpenRouterModels> log, IHttpClientFactory? httpClientFactory = null)
{
    private static readonly TimeSpan FreshDuration = TimeSpan.FromHours(1);
    private static readonly TimeSpan BackoffDuration = TimeSpan.FromMinutes(3);

    /// <summary>Upper bound on a background catalog refresh, independent of the caller's request lifetime.</summary>
    internal TimeSpan BackgroundRefreshTimeout { get; set; } = TimeSpan.FromSeconds(15);

    // Keyed by IMemoryCache so transient OpenRouterModels instances share one in-flight refresh slot per list
    // within a host while separate test hosts and caches remain isolated.
    private static readonly ConditionalWeakTable<IMemoryCache, ConcurrentDictionary<string, RefreshSlot>> Refreshes = new();

    private sealed class RefreshSlot
    {
        public bool InFlight;
        public Task Active = Task.CompletedTask;
    }

    public Task<IReadOnlyList<OpenRouterModel>?> ListAsync(CancellationToken ct) =>
        LoadAsync("models?sort=top-weekly", "openrouter-models", Parse, ct);

    /// <summary>Decision models for the food matcher (SPEC 6.1); aliases such as ~typesafe/jev-latest are left out.</summary>
    public Task<IReadOnlyList<OpenRouterModel>?> ListDecisionsAsync(CancellationToken ct) =>
        LoadAsync("models?output_modalities=decisions", "openrouter-decision-models", ParseDecisions, ct);

    private async Task<IReadOnlyList<OpenRouterModel>?> LoadAsync(string url, string key, Func<JsonNode?, List<OpenRouterModel>> parse, CancellationToken ct)
    {
        var lastGoodKey = key + "-last-good";
        var backoffKey = key + "-refresh-backoff";
        if (cache.TryGetValue(key, out IReadOnlyList<OpenRouterModel>? fresh)
            || cache.TryGetValue(backoffKey, out fresh))
        {
            return fresh;
        }

        if (cache.Get<IReadOnlyList<OpenRouterModel>>(lastGoodKey) is { } stale)
        {
            StartBackgroundRefresh(url, key, parse, lastGoodKey, backoffKey);
            return stale;
        }

        return await FetchAsync(http, url, key, parse, lastGoodKey, backoffKey, callerCt: ct, requestCt: ct);
    }

    private void StartBackgroundRefresh(string url, string key, Func<JsonNode?, List<OpenRouterModel>> parse, string lastGoodKey, string backoffKey)
    {
        var slot = Refreshes.GetOrCreateValue(cache).GetOrAdd(key, _ => new RefreshSlot());
        lock (slot)
        {
            if (slot.InFlight
                || cache.TryGetValue(key, out IReadOnlyList<OpenRouterModel>? _)
                || cache.TryGetValue(backoffKey, out IReadOnlyList<OpenRouterModel>? _))
            {
                return;
            }

            slot.InFlight = true;
            try
            {
                slot.Active = Task.Run(() => RefreshInBackgroundAsync(slot, url, key, parse, lastGoodKey, backoffKey));
            }
            catch
            {
                slot.InFlight = false;
                throw;
            }
        }
    }

    private async Task RefreshInBackgroundAsync(RefreshSlot slot, string url, string key, Func<JsonNode?, List<OpenRouterModel>> parse, string lastGoodKey, string backoffKey)
    {
        try
        {
            using var timeout = new CancellationTokenSource(BackgroundRefreshTimeout);
            if (httpClientFactory is not null)
            {
                using var client = httpClientFactory.CreateClient(nameof(OpenRouterModels));
                await FetchAsync(client, url, key, parse, lastGoodKey, backoffKey, callerCt: CancellationToken.None, requestCt: timeout.Token);
            }
            else
            {
                await FetchAsync(http, url, key, parse, lastGoodKey, backoffKey, callerCt: CancellationToken.None, requestCt: timeout.Token);
            }
        }
        catch (ObjectDisposedException)
        {
            // The host or cache is shutting down.
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Background refresh of the OpenRouter model list {Url} failed", url);
            try
            {
                if (cache.Get<IReadOnlyList<OpenRouterModel>>(lastGoodKey) is { } lastGood)
                {
                    cache.Set(backoffKey, lastGood, BackoffDuration);
                }
            }
            catch (ObjectDisposedException)
            {
            }
        }
        finally
        {
            lock (slot)
            {
                slot.InFlight = false;
            }
        }
    }

    private async Task<IReadOnlyList<OpenRouterModel>?> FetchAsync(
        HttpClient client,
        string url,
        string key,
        Func<JsonNode?, List<OpenRouterModel>> parse,
        string lastGoodKey,
        string backoffKey,
        CancellationToken callerCt,
        CancellationToken requestCt)
    {
        var call = new AiAttempt(log, "models", null);
        try
        {
            var models = parse(await client.GetFromJsonAsync<JsonNode>(url, requestCt));
            if (models.Count > 0)
            {
                cache.Set(key, models, FreshDuration);
                cache.Remove(backoffKey);
                cache.Set(lastGoodKey, models);
                return models;
            }

            call.Failed(AiAttempt.EmptyList);
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException || ex is OperationCanceledException && !callerCt.IsCancellationRequested)
        {
            log.LogWarning(ex, "Could not load the OpenRouter model list {Url}", url);
            if (ex is HttpRequestException { StatusCode: { } code })
            {
                call.Answered(code);
            }

            call.Failed(ex switch
            {
                HttpRequestException { StatusCode: not null } => AiAttempt.ErrorStatus,
                HttpRequestException httpEx => AiAttempt.Reason(httpEx),
                OperationCanceledException => AiAttempt.TimedOut,
                _ => AiAttempt.Unreadable,
            });
        }

        var lastGood = cache.Get<IReadOnlyList<OpenRouterModel>>(lastGoodKey);
        if (lastGood is not null)
        {
            // Use a separate entry so a failed refresh cannot replace a concurrent successful refresh.
            cache.Set(backoffKey, lastGood, BackoffDuration);
        }
        return lastGood;
    }

    /// <summary>Waits for any in-flight background refreshes tied to this cache to complete.</summary>
    internal Task WaitForRefreshesAsync()
    {
        if (!Refreshes.TryGetValue(cache, out var slots))
        {
            return Task.CompletedTask;
        }

        var tasks = new List<Task>();
        foreach (var slot in slots.Values)
        {
            lock (slot)
            {
                tasks.Add(slot.Active);
            }
        }

        return Task.WhenAll(tasks);
    }

    /// <summary>Speech-to-text models for voice input (SPEC 6.7); batch variants are left out.</summary>
    public Task<IReadOnlyList<OpenRouterModel>?> ListTranscribersAsync(CancellationToken ct) =>
        LoadAsync("models?output_modalities=transcription", "openrouter-transcription-models", ParseTranscribers, ct);

    public async Task<OpenRouterModel?> FindAsync(string id, CancellationToken ct) =>
        (await ListAsync(ct))?.FirstOrDefault(m => m.Id == id);

    internal static List<OpenRouterModel> Parse(JsonNode? response)
    {
        var models = new List<OpenRouterModel>();
        var rank = -1;
        foreach (var m in response?["data"]?.AsArray() ?? [])
        {
            rank++;
            var id = Str(m?["id"]);
            var parameters = Strings(m?["supported_parameters"]);
            var output = Strings(m?["architecture"]?["output_modalities"]);
            var input = Strings(m?["architecture"]?["input_modalities"]);
            // Batch variants are asynchronous; openrouter/* routers pick a different model per request.
            if (id is null || id.EndsWith(":batch", StringComparison.Ordinal) || id.StartsWith("openrouter/", StringComparison.Ordinal)
                || !parameters.Contains("structured_outputs") || !parameters.Contains("response_format")
                || output is not ["text"])
            {
                continue;
            }

            var prompt = Price(m?["pricing"]?["prompt"]);
            var completion = Price(m?["pricing"]?["completion"]);
            if (prompt < 0 || completion < 0)
            {
                continue; // routers such as openrouter/auto have no fixed price
            }

            var (provider, name) = Names(m, id);
            models.Add(new OpenRouterModel(
                id,
                provider,
                name,
                prompt,
                completion,
                parameters.Contains("temperature"),
                parameters.Contains("reasoning") ? LowestEffort(m?["reasoning"]) : null,
                input.Contains("image"),
                rank,
                Created(m),
                Expires(m),
                parameters.Contains("reasoning") ? EffortsOf(m?["reasoning"]) : []));
        }

        return models.OrderBy(m => m.Provider, StringComparer.OrdinalIgnoreCase).ThenBy(m => m.PromptPerMillion + m.CompletionPerMillion).ThenBy(m => m.Name).ToList();
    }

    /// <summary>Decision models priced per input token, newest first within each provider.</summary>
    internal static List<OpenRouterModel> ParseDecisions(JsonNode? response)
    {
        var models = new List<OpenRouterModel>();
        foreach (var m in response?["data"]?.AsArray() ?? [])
        {
            var id = Str(m?["id"]);
            // An alias (~provider/model-latest) can move to a new version under the matcher's thresholds.
            if (id is null || id.StartsWith('~') || !Strings(m?["architecture"]?["output_modalities"]).Contains("decisions"))
            {
                continue;
            }

            var prompt = Price(m?["pricing"]?["prompt"]);
            if (prompt < 0)
            {
                continue;
            }

            var (provider, name) = Names(m, id);
            models.Add(new OpenRouterModel(id, provider, name, prompt, 0, false, null,
                Strings(m?["architecture"]?["input_modalities"]).Contains("image"), null, Created(m), Expires(m)));
        }

        return models.OrderBy(m => m.Provider, StringComparer.OrdinalIgnoreCase).ThenByDescending(m => m.Created).ThenBy(m => m.Name).ToList();
    }

    /// <summary>
    /// Speech-to-text models, by provider then name. OpenRouter gives their price in each provider's own unit with no
    /// field saying which: per token when there is an output price, otherwise per second of audio, or per hour when
    /// the price is a cent or more (no provider charges that much per second: $36 an hour).
    /// </summary>
    internal static List<OpenRouterModel> ParseTranscribers(JsonNode? response)
    {
        var models = new List<OpenRouterModel>();
        foreach (var m in response?["data"]?.AsArray() ?? [])
        {
            var id = Str(m?["id"]);
            // Batch variants answer later, not while the user waits with the microphone.
            if (id is null || id.EndsWith(":batch", StringComparison.Ordinal) || id.StartsWith('~')
                || !Strings(m?["architecture"]?["output_modalities"]).Contains("transcription"))
            {
                continue;
            }

            var prompt = UnitPrice(m?["pricing"]?["prompt"]);
            // A model billed only for its audio may leave the output price out.
            var completion = m?["pricing"]?["completion"] is null ? 0 : UnitPrice(m["pricing"]!["completion"]);
            if (prompt < 0 || completion < 0)
            {
                continue;
            }

            var perToken = completion > 0;
            var (provider, name) = Names(m, id);
            models.Add(new OpenRouterModel(id, provider, name,
                perToken ? Math.Round(prompt * 1_000_000m, 4) : 0, perToken ? Math.Round(completion * 1_000_000m, 4) : 0,
                false, null, Created: Created(m), Expires: Expires(m),
                AudioPerMinute: perToken ? null : prompt >= 0.01m ? prompt / 60 : prompt * 60));
        }

        return models.OrderBy(m => m.Provider, StringComparer.OrdinalIgnoreCase).ThenBy(m => m.Name).ToList();
    }

    /// <summary>"Google: Gemini 3.5 Flash" is provider "Google", name "Gemini 3.5 Flash".</summary>
    private static (string Provider, string Name) Names(JsonNode? m, string id)
    {
        var name = Str(m?["name"]) ?? id;
        var colon = name.IndexOf(": ", StringComparison.Ordinal);
        return colon > 0 ? (name[..colon], name[(colon + 2)..]) : (id.Split('/')[0].TrimStart('~'), name);
    }

    private static DateTimeOffset? Created(JsonNode? m) =>
        m?["created"] is JsonValue v && v.TryGetValue<long>(out var seconds) && seconds > 0 ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;

    private static DateOnly? Expires(JsonNode? m) =>
        DateOnly.TryParseExact(Str(m?["expiration_date"]), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    /// <summary>The efforts are listed highest first; "none" is not allowed when reasoning is mandatory.</summary>
    private static string? LowestEffort(JsonNode? reasoning) => EffortsOf(reasoning) is { Count: > 0 } efforts ? efforts[^1] : null;

    /// <summary>The supported efforts as OpenRouter lists them, highest first, without "none" when reasoning is mandatory.</summary>
    private static List<string> EffortsOf(JsonNode? reasoning)
    {
        var efforts = Strings(reasoning?["supported_efforts"]);
        if (reasoning?["mandatory"] is JsonValue v && v.TryGetValue<bool>(out var mandatory) && mandatory)
        {
            efforts.Remove("none");
        }

        return efforts;
    }

    private static decimal Price(JsonNode? perToken) => UnitPrice(perToken) is var p and >= 0 ? Math.Round(p * 1_000_000m, 4) : -1;

    /// <summary>The price as listed, per whatever unit the provider bills; -1 when missing or unreadable.</summary>
    private static decimal UnitPrice(JsonNode? price) =>
        decimal.TryParse(Str(price), NumberStyles.Float, CultureInfo.InvariantCulture, out var p) ? p : -1;

    private static string? Str(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s : null;

    private static List<string> Strings(JsonNode? node) =>
        node is JsonArray a ? a.Select(Str).OfType<string>().ToList() : [];
}
