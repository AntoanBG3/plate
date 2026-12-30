using System.Diagnostics;
using System.Text.Json.Nodes;
using Plate.Core.Domain;
using Plate.Web.Data;
using Plate.Web.Features.Counting;

namespace Plate.Web.Integrations;

/// <summary>
/// Records each OpenRouter POST an account's request makes: the task, the model, tokens, cost, time and whether it
/// failed (SPEC 11). It sits in front of every AI client, so no integration has to remember to. OpenRouter puts the
/// cost in every answer's usage block. A call without a signed-in user (the CLI's tests and evals) has no row, but counts in
/// the anonymous daily totals like any other. Recording never changes or fails the call.
/// </summary>
public sealed class AiUsageRecorder(string task, ICurrentUser currentUser, IServiceScopeFactory scopes, TimeProvider time, DailyTotals totals,
    ILogger<AiUsageRecorder> log, IHttpContextAccessor? httpContext = null)
    : DelegatingHandler
{
    /// <summary>
    /// The model a request asks for, set by a client whose answer doesn't name it, so a large body (a recording) isn't
    /// read back to find it.
    /// </summary>
    public static readonly HttpRequestOptionsKey<string> ModelOption = new("plate.ai-model");

    private static readonly AsyncLocal<string?> Behalf = new();

    /// <summary>
    /// The account the calls of this background job are recorded for: the one that started it, whose request has ended by the
    /// time most of them are made. It only says who spends, never whose data is read.
    /// </summary>
    public static void RecordFor(string? userId) => Behalf.Value = userId;

    public static AiUsageRecorder For(IServiceProvider services, string task) =>
        ActivatorUtilities.CreateInstance<AiUsageRecorder>(services, task);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (request.Method != HttpMethod.Post)
        {
            return await base.SendAsync(request, ct);
        }

        var clock = Stopwatch.StartNew();
        HttpResponseMessage? response = null;
        var abortedByClient = false;
        try
        {
            response = await base.SendAsync(request, ct);
            // Buffered, so the integration still reads the whole answer after this one has.
            await response.Content.LoadIntoBufferAsync(ct);
            return response;
        }
        catch (OperationCanceledException) when (httpContext?.HttpContext?.RequestAborted.IsCancellationRequested == true)
        {
            // The browser left or submitted early (e.g. Check foods saved before an estimate finished): not a failed AI call.
            abortedByClient = true;
            throw;
        }
        finally
        {
            if (!abortedByClient)
            {
                await RecordAsync(currentUser.UserId ?? Behalf.Value, request, response, clock.Elapsed);
            }
        }
    }

    private async Task RecordAsync(string? userId, HttpRequestMessage request, HttpResponseMessage? response, TimeSpan took)
    {
        try
        {
            JsonNode? answer = null;
            if (response is { IsSuccessStatusCode: true })
            {
                try
                {
                    answer = JsonNode.Parse(await response.Content.ReadAsStringAsync(CancellationToken.None));
                }
                catch (System.Text.Json.JsonException)
                {
                    // Not JSON: the call is recorded without usage.
                }
            }

            var usage = (answer as JsonObject)?["usage"] as JsonObject;
            var cost = usage?["cost"] is JsonValue c && c.TryGetValue<decimal>(out var usd) ? usd : (decimal?)null;
            var failed = response is not { IsSuccessStatusCode: true };
            totals.CountAi(task, failed, took, cost);
            if (userId is null)
            {
                return;
            }

            var model = Text((answer as JsonObject)?["model"])
                ?? (request.Options.TryGetValue(ModelOption, out var asked) ? asked : await RequestedModelAsync(request));
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.AiCalls.Add(new AiCall
            {
                UserId = userId,
                At = time.GetUtcNow(),
                Task = task,
                Model = model is { Length: > AiCall.MaxModelLength } ? model[..AiCall.MaxModelLength] : model,
                // Chat completions say prompt/completion tokens; the decisions API says input/output.
                InputTokens = Int(usage?["prompt_tokens"]) ?? Int(usage?["input_tokens"]),
                OutputTokens = Int(usage?["completion_tokens"]) ?? Int(usage?["output_tokens"]),
                Cost = cost,
                DurationMs = (int)took.TotalMilliseconds,
                Failed = failed,
            });
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Couldn't record a {Task} call's usage.", task);
        }
    }

    private static async Task<string?> RequestedModelAsync(HttpRequestMessage request)
    {
        try
        {
            return request.Content is null ? null : Text(JsonNode.Parse(await request.Content.ReadAsStringAsync(CancellationToken.None))?["model"]);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;

    private static int? Int(JsonNode? node) => node is JsonValue v && v.TryGetValue<int>(out var i) ? i : null;
}
