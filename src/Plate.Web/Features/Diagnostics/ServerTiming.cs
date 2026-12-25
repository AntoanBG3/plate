using System.Data.Common;
using System.Diagnostics;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Options;

namespace Plate.Web.Features.Diagnostics;

/// <summary>
/// Database time and query count for the current request, filled in by <see cref="DbTimingInterceptor"/>, and the route
/// it was for, filled in by <see cref="RequestRouteMiddleware"/>.
/// </summary>
public sealed class RequestDbStats
{
    public int Queries;
    public double Milliseconds;
    public bool Routed;
    public Endpoint? Endpoint;
}

/// <summary>Counts EF commands per request. Registered as a singleton; the per-request totals live in HttpContext.Items.</summary>
public sealed class DbTimingInterceptor(IHttpContextAccessor accessor) : DbCommandInterceptor
{
    private void Record(CommandExecutedEventData data)
    {
        if (accessor.HttpContext?.Items[typeof(RequestDbStats)] is RequestDbStats stats)
        {
            stats.Queries++;
            stats.Milliseconds += data.Duration.TotalMilliseconds;
        }
    }

    public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
    {
        Record(eventData);
        return ValueTask.FromResult(result);
    }

    public override ValueTask<object?> ScalarExecutedAsync(DbCommand command, CommandExecutedEventData eventData, object? result, CancellationToken cancellationToken = default)
    {
        Record(eventData);
        return ValueTask.FromResult(result);
    }

    public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        Record(eventData);
        return ValueTask.FromResult(result);
    }
}

/// <summary>When a request is slow enough to log (SPEC 10), in milliseconds; 0 turns that limit off.</summary>
public sealed class SlowRequestOptions
{
    public double AppMs { get; set; } = 1000;
    public double DbMs { get; set; } = 500;

    /// <summary>Instead of <see cref="AppMs"/> where the request waits for an AI model, which takes seconds when all is well.</summary>
    public double AiAppMs { get; set; } = 20_000;
}

/// <summary>
/// Adds a Server-Timing header so page cost shows in the browser's network panel and in the nav benchmark, and logs a
/// request that was slow. The log names the route's template, never the path: a path can hold a token or an id, and a
/// query the words searched for.
/// </summary>
public sealed class ServerTimingMiddleware(RequestDelegate next, IOptions<SlowRequestOptions> limits, ILogger<ServerTimingMiddleware> log)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var start = Stopwatch.GetTimestamp();
        var stats = new RequestDbStats();
        context.Items[typeof(RequestDbStats)] = stats;
        context.Response.OnStarting(() =>
        {
            var app = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            context.Response.Headers.Append("Server-Timing",
                FormattableString.Invariant($"app;dur={app:0.0}, db;dur={stats.Milliseconds:0.0};desc=\"{stats.Queries} queries\""));
            return Task.CompletedTask;
        });
        try
        {
            await next(context);
        }
        finally
        {
            LogIfSlow(context, Stopwatch.GetElapsedTime(start).TotalMilliseconds, stats);
        }
    }

    private void LogIfSlow(HttpContext context, double app, RequestDbStats stats)
    {
        if (StartupWarmUp.IsWarmUpRequest(context))
        {
            return;
        }

        var appLimit = WaitsForAi(stats.Endpoint) ? limits.Value.AiAppMs : limits.Value.AppMs;
        if (!Over(app, appLimit) && !Over(stats.Milliseconds, limits.Value.DbMs))
        {
            return;
        }

        log.LogWarning("Slow request: {Method} {Route}, status {Status}, app {AppMs} ms, db {DbMs} ms, {Queries} queries, trace {TraceId}",
            context.Request.Method, (stats.Endpoint as RouteEndpoint)?.RoutePattern.RawText ?? "(no route)", context.Response.StatusCode,
            (long)app, (long)stats.Milliseconds, stats.Queries, Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier);
    }

    private static bool Over(double ms, double limit) => limit > 0 && ms >= limit;

    /// <summary>The routes that spend the OpenRouter balance while the user waits are the ones with an AI rate limit (SPEC 9).</summary>
    private static bool WaitsForAi(Endpoint? endpoint) =>
        endpoint?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName?.StartsWith("ai-", StringComparison.Ordinal) == true;
}

/// <summary>
/// Right after routing, keeps the route a request was for. After an error the pipeline runs again for the error page, and
/// the route that was slow is the first one.
/// </summary>
public sealed class RequestRouteMiddleware(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext context)
    {
        if (context.Items[typeof(RequestDbStats)] is RequestDbStats { Routed: false } stats)
        {
            stats.Routed = true;
            stats.Endpoint = context.GetEndpoint();
        }

        return next(context);
    }
}
