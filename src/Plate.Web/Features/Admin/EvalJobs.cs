using Plate.Core.Text;
using Plate.Web.Features.Feedback;
using Plate.Web.Integrations;

namespace Plate.Web.Features.Admin;

/// <summary>An evaluation started from the admin area: its progress, then its report or why it failed.</summary>
public sealed record EvalJob(EvalRequest Request, DateTimeOffset StartedAt, int Done, int Total, EvalReport? Report, string? Error, DateTimeOffset? FinishedAt)
{
    public bool Running => FinishedAt is null;
}

/// <summary>
/// Runs the parse evaluation in the background for the admin area (SPEC 12): one at a time, in its own scope, with
/// the last result kept in memory until the next run or a restart. The CLI's <c>feedback eval</c> runs it directly.
/// </summary>
public sealed class EvalJobs(IServiceScopeFactory scopes, IHostApplicationLifetime lifetime, TimeProvider time, ILogger<EvalJobs> log)
{
    public const int MaxLimit = 20;

    private readonly Lock gate = new();
    private EvalJob? current, single;

    /// <summary>The try of many meals, from the page for it.</summary>
    public EvalJob? Current
    {
        get
        {
            lock (gate)
            {
                return current;
            }
        }
    }

    /// <summary>The try of one meal, from its own page; it doesn't replace the result of many.</summary>
    public EvalJob? Single
    {
        get
        {
            lock (gate)
            {
                return single;
            }
        }
    }

    /// <summary>Starts a run; false when one is already running.</summary>
    /// <param name="by">The account that started it, whose spending it is.</param>
    public bool TryStart(EvalRequest request, string? by)
    {
        request = request with { Limit = Math.Clamp(request.Limit, 1, MaxLimit) };
        lock (gate)
        {
            if (current is { Running: true } || single is { Running: true })
            {
                return false;
            }

            Slot(request) = new EvalJob(request, time.GetUtcNow(), 0, 0, null, null, null);
        }

        _ = Task.Run(() => RunAsync(request, by, lifetime.ApplicationStopping));
        return true;
    }

    private async Task RunAsync(EvalRequest request, string? by, CancellationToken ct)
    {
        AiUsageRecorder.RecordFor(by);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var report = await scope.ServiceProvider.GetRequiredService<IParseEvaluator>().RunAsync(request,
                (_, done, total) => Update(request, j => j with { Done = done, Total = total }), ct);
            Update(request, j => j with { Report = report, Done = report.Cases.Count, Total = report.Cases.Count, FinishedAt = time.GetUtcNow() });
        }
        catch (Exception ex)
        {
            if (ex is not ValidationException)
            {
                log.LogWarning(ex, "Admin evaluation failed.");
            }

            var message = ex is ValidationException v ? v.Text.Format : ex is OperationCanceledException ? "Stopped by a restart." : ex.Message;
            Update(request, j => j with { Error = message, FinishedAt = time.GetUtcNow() });
        }
    }

    private ref EvalJob? Slot(EvalRequest request) => ref request.RunId is null ? ref current : ref single;

    private void Update(EvalRequest request, Func<EvalJob, EvalJob> change)
    {
        lock (gate)
        {
            ref var job = ref Slot(request);
            if (job is not null)
            {
                job = change(job);
            }
        }
    }
}
