using Plate.Core.Domain;
using Plate.Web.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Plate.Web.Features.Counting;

public sealed class DailyTotalsOptions
{
    /// <summary>Off stops all counting; what was counted before stays until its time is up (SPEC 11).</summary>
    public bool Enabled { get; set; } = true;
}

/// <summary>The ways of logging food that are counted. The names are stored, so don't change one.</summary>
public static class FoodFeatures
{
    public const string Text = "food.text";
    public const string Voice = "food.voice";
    public const string Photo = "food.photo";
    public const string Barcode = "food.barcode";
    public const string Label = "food.label";
    public const string Manual = "food.manual";
    public const string Search = "food.search";
    public const string Recent = "food.recent";
    public const string Quick = "food.quick";
    public const string SavedMeal = "food.saved-meal";

    public static string For(EntrySource source) => source switch
    {
        EntrySource.Ai => Text,
        EntrySource.Barcode => Barcode,
        EntrySource.Search => Search,
        EntrySource.Recent => Recent,
        EntrySource.Quick => Quick,
        _ => Manual,
    };
}

/// <summary>
/// Anonymous totals per UTC day (SPEC 11). Counting only adds to numbers in memory, so it can't slow or fail a request;
/// <see cref="DailyTotalsWorker"/> adds them to the table every few seconds, and again when the app stops. What can't be
/// saved is kept for the next try; a crash loses at most the last few seconds.
/// </summary>
public sealed class DailyTotals(IServiceScopeFactory scopes, TimeProvider time, IOptions<DailyTotalsOptions> options, ILogger<DailyTotals> log)
{
    private readonly record struct Key(DateOnly Day, TotalKind Kind, string Name);

    private readonly record struct Sum(long Count, long Failures, long DurationMs, decimal Cost)
    {
        public static Sum operator +(Sum a, Sum b) =>
            new(a.Count + b.Count, a.Failures + b.Failures, a.DurationMs + b.DurationMs, a.Cost + b.Cost);
    }

    /// <summary>Names come from the app, so there are a few dozen a day; a bug that made up names can't fill the memory.</summary>
    private const int MaxPending = 1000;

    private readonly Lock gate = new();
    private readonly SemaphoreSlim saving = new(1, 1);
    private Dictionary<Key, Sum> pending = [];

    public bool Enabled => options.Value.Enabled;

    public void CountFeature(string feature) => Add(TotalKind.Feature, feature, new Sum(1, 0, 0, 0));

    public void CountError(ErrorOrigin origin, string type) =>
        Add(TotalKind.Error, origin == ErrorOrigin.Server ? $"server.{type}" : $"client.{BrowserErrors.Known(type)}", new Sum(1, 0, 0, 0));

    public void CountCall(string provider, bool failed, TimeSpan took) =>
        Add(TotalKind.External, provider, new Sum(1, failed ? 1 : 0, (long)took.TotalMilliseconds, 0));

    public void CountAi(string task, bool failed, TimeSpan took, decimal? cost) =>
        Add(TotalKind.Ai, task, new Sum(1, failed ? 1 : 0, (long)took.TotalMilliseconds, cost ?? 0));

    private void Add(TotalKind kind, string name, Sum sum)
    {
        if (!Enabled)
        {
            return;
        }

        var key = new Key(DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime), kind, name.Length > DailyTotal.MaxNameLength ? name[..DailyTotal.MaxNameLength] : name);
        lock (gate)
        {
            Merge(key, sum);
        }
    }

    private void Merge(Key key, Sum sum)
    {
        if (pending.TryGetValue(key, out var before))
        {
            pending[key] = before + sum;
        }
        else if (pending.Count < MaxPending)
        {
            pending[key] = sum;
        }
    }

    /// <summary>
    /// Adds what was counted since the last time to the table, after any save already under way. Never throws; a failure
    /// keeps the counts for the next call.
    /// </summary>
    public async Task FlushAsync(CancellationToken ct)
    {
        try
        {
            await saving.WaitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        try
        {
            await SavePendingAsync(ct);
        }
        finally
        {
            saving.Release();
        }
    }

    private async Task SavePendingAsync(CancellationToken ct)
    {
        Dictionary<Key, Sum> taken;
        lock (gate)
        {
            if (pending.Count == 0)
            {
                return;
            }

            (taken, pending) = (pending, []);
        }

        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            // All or nothing, so a batch that failed can be added again without counting part of it twice.
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            // In one order everywhere: two processes (the app and a CLI command) updating the same rows can't deadlock.
            foreach (var (key, sum) in taken.OrderBy(t => t.Key.Day).ThenBy(t => t.Key.Kind).ThenBy(t => t.Key.Name, StringComparer.Ordinal))
            {
                var kind = key.Kind.ToString();
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO "DailyTotals" ("Day", "Kind", "Name", "Count", "Failures", "DurationMs", "Cost")
                    VALUES ({key.Day}, {kind}, {key.Name}, {sum.Count}, {sum.Failures}, {sum.DurationMs}, {sum.Cost})
                    ON CONFLICT ("Day", "Kind", "Name") DO UPDATE SET
                        "Count" = "DailyTotals"."Count" + EXCLUDED."Count",
                        "Failures" = "DailyTotals"."Failures" + EXCLUDED."Failures",
                        "DurationMs" = "DailyTotals"."DurationMs" + EXCLUDED."DurationMs",
                        "Cost" = "DailyTotals"."Cost" + EXCLUDED."Cost"
                    """, ct);
            }

            await transaction.CommitAsync(ct);
        }
        catch (Exception ex)
        {
            lock (gate)
            {
                foreach (var (key, sum) in taken)
                {
                    Merge(key, sum);
                }
            }

            log.LogWarning("Daily totals couldn't be saved ({ExceptionType}); they are kept for the next try", ex.GetType().Name);
        }
    }
}

/// <summary>Saves the totals every few seconds, and what is left when the app stops.</summary>
public sealed class DailyTotalsWorker(DailyTotals totals) : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(10);

    /// <summary>For the last save: the app has 10 seconds to stop before Docker kills it.</summary>
    private static readonly TimeSpan LastTry = TimeSpan.FromSeconds(3);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await totals.FlushAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // The app is stopping.
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        using var last = new CancellationTokenSource(LastTry);
        await totals.FlushAsync(last.Token);
    }
}

/// <summary>Counts each request a client makes to one outside service, whoever it is for (SPEC 11).</summary>
public sealed class ExternalCallCounter(string provider, DailyTotals totals, TimeProvider time) : DelegatingHandler
{
    public const string OpenRouter = "openrouter";
    public const string OpenFoodFacts = "openfoodfacts";
    public const string Telegram = "telegram";
    public const string Cloudflare = "cloudflare";
    public const string Push = "push";

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var started = time.GetTimestamp();
        HttpResponseMessage? response = null;
        try
        {
            response = await base.SendAsync(request, ct);
            // The whole answer, so its time and a connection lost half way both count.
            await response.Content.LoadIntoBufferAsync(ct);
            return response;
        }
        catch
        {
            response?.Dispose();
            response = null;
            throw;
        }
        finally
        {
            // Open Food Facts answers 404 for a product it doesn't have, and a push service 404 or 410 for a browser that
            // no longer takes messages: answers, not failures.
            var failed = response is not { IsSuccessStatusCode: true }
                && !(provider is OpenFoodFacts or Push && response?.StatusCode == System.Net.HttpStatusCode.NotFound)
                && !(provider == Push && response?.StatusCode == System.Net.HttpStatusCode.Gone);
            totals.CountCall(provider, failed, time.GetElapsedTime(started));
        }
    }
}

public static class ExternalCallCounterExtensions
{
    /// <summary>Counts this client's requests under <paramref name="provider"/>.</summary>
    public static IHttpClientBuilder CountCalls(this IHttpClientBuilder client, string provider) =>
        client.AddHttpMessageHandler(sp => ActivatorUtilities.CreateInstance<ExternalCallCounter>(sp, provider));
}

/// <summary>
/// The error names browsers use. A browser's report is text the app didn't write, so a name outside this list is counted
/// as "other" instead of being kept.
/// </summary>
public static class BrowserErrors
{
    private static readonly HashSet<string> Names = new(StringComparer.Ordinal)
    {
        "Error", "TypeError", "ReferenceError", "RangeError", "SyntaxError", "EvalError", "URIError", "AggregateError", "InternalError",
        "AbortError", "ConstraintError", "DataCloneError", "DataError", "EncodingError", "HierarchyRequestError", "IndexSizeError",
        "InvalidAccessError", "InvalidCharacterError", "InvalidModificationError", "InvalidNodeTypeError", "InvalidStateError",
        "NetworkError", "NotAllowedError", "NotFoundError", "NotReadableError", "NotSupportedError", "OperationError",
        "OverconstrainedError", "QuotaExceededError", "SecurityError", "TimeoutError", "TransactionInactiveError", "UnknownError",
        "VersionError", "WrongDocumentError",
    };

    public static string Known(string type) => Names.Contains(type) ? type : "other";
}
