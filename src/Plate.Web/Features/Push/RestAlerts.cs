using System.Collections.Concurrent;
using Plate.Core.Domain;
using Plate.Web.Data;
using Plate.Web.Features.Localization;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Features.Push;

/// <summary>
/// "Rest over" on a locked phone, whose browser stops the timer on the page (SPEC 6.9). The page says when the rest ends
/// and takes it back when it is skipped or ends in view. One per account, kept in memory: a restart loses at most the
/// rests of that moment.
/// </summary>
public sealed class RestAlerts(IServiceScopeFactory scopes, Localizer localizer, TimeProvider time, IHostApplicationLifetime app, ILogger<RestAlerts> log)
{
    public const int MaxSeconds = 3600;

    /// <summary>Two lines on a phone take about 80; the message itself holds 4 KB.</summary>
    public const int MaxNextLength = 200;

    /// <summary>A later "rest over" is of no use, so the push service drops it after this.</summary>
    private static readonly TimeSpan Keep = TimeSpan.FromSeconds(60);

    private readonly ConcurrentDictionary<string, CancellationTokenSource> waiting = new();

    /// <summary>How many rests are being waited for.</summary>
    public int Count => waiting.Count;

    /// <param name="next">The next set, as the page says it: it also knows what is typed and not logged yet.</param>
    public void Schedule(string userId, string endpoint, int sessionId, int seconds, string? next, Language language)
    {
        var cancel = CancellationTokenSource.CreateLinkedTokenSource(app.ApplicationStopping);
        waiting.AddOrUpdate(userId, cancel, (_, old) =>
        {
            Stop(old);
            return cancel;
        });
        // It outlives the request, so it takes none of the request's context with it.
        using (ExecutionContext.SuppressFlow())
        {
            _ = Task.Run(() => WaitAsync(userId, endpoint, sessionId, TimeSpan.FromSeconds(Math.Clamp(seconds, 1, MaxSeconds)), next, language, cancel));
        }
    }

    public void Cancel(string userId)
    {
        if (waiting.TryRemove(userId, out var old))
        {
            Stop(old);
        }
    }

    private static string Cut(string? next) => next is null ? "" : next.Length > MaxNextLength ? next[..MaxNextLength] : next;

    private static void Stop(CancellationTokenSource rest)
    {
        try
        {
            rest.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // It ended at this very moment.
        }
    }

    private async Task WaitAsync(string userId, string endpoint, int sessionId, TimeSpan rest, string? next, Language language, CancellationTokenSource cancel)
    {
        try
        {
            await Task.Delay(rest, time, cancel.Token);
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            if (!await db.Sessions.IgnoreQueryFilters().AnyAsync(s => s.Id == sessionId && s.UserId == userId && s.EndedAt == null, cancel.Token))
            {
                return;
            }

            // Only the phone the rest was started on, and only while it still belongs to this account.
            var to = await db.PushSubscriptions.IgnoreQueryFilters().AsNoTracking()
                .SingleOrDefaultAsync(s => s.UserId == userId && s.Endpoint == endpoint, cancel.Token);
            if (to is not null)
            {
                var text = localizer.In(language, L => new PushNotification(L["Rest over"], Cut(next), $"/train/sessions/{sessionId}", "rest"));
                await scope.ServiceProvider.GetRequiredService<PushSender>().SendAsync(to, text, Keep, cancel.Token);
            }
        }
        catch (OperationCanceledException)
        {
            // Skipped, replaced by a new rest, or the app is stopping.
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "A rest alert failed.");
        }
        finally
        {
            waiting.TryRemove(new KeyValuePair<string, CancellationTokenSource>(userId, cancel));
            cancel.Dispose();
        }
    }
}
