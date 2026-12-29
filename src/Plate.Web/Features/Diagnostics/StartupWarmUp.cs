using System.Diagnostics;
using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Core.Time;
using Plate.Core.Training;
using Plate.Web.Data;
using Plate.Web.Features.Analytics;
using Plate.Web.Features.Food;
using Plate.Web.Features.Training;

namespace Plate.Web.Features.Diagnostics;

/// <summary>Outcome of one in-process warm-up request.</summary>
public sealed record WarmUpResult(string Path, int StatusCode, long Bytes, long ElapsedMs, string? Error = null);

/// <summary>Summary of a startup warm-up run.</summary>
public sealed record WarmUpSummary(bool Ran, long ElapsedMs, IReadOnlyList<WarmUpResult> Results)
{
    public static readonly WarmUpSummary Skipped = new(Ran: false, ElapsedMs: 0, Results: []);
}

/// <summary>
/// Warms the main authenticated pages once after the app starts listening, using in-process read-only requests so the
/// first real user does not pay the cold JIT, Razor and EF query compilation cost. Writes nothing to the database.
/// </summary>
public sealed class StartupWarmUp(
    IServiceScopeFactory scopes,
    IOptionsMonitor<CookieAuthenticationOptions> cookieOptions,
    IHttpContextAccessor accessor,
    IHostApplicationLifetime lifetime,
    IConfiguration config,
    TimeProvider time,
    ILogger<StartupWarmUp> log) : IHostedService
{
    private static readonly object MarkerKey = new();
    private static readonly object ExceptionKey = new();

    /// <summary>Sentinel user id for read-only warm-up requests. Never trusted without <see cref="MarkerKey"/>.</summary>
    internal const string UserId = "__warmup__";

    internal static readonly IReadOnlyList<string> Paths =
    [
        "/today",
        "/food",
        "/train",
        "/progress",
        "/food/add?tab=recent&meal=Lunch",
        "/food/add?tab=search&q=chicken&meal=Lunch",
        "/settings",
        "/train/history",
        "/train/templates",
        "/train/exercises",
        "/progress/analysis",
        "/progress/measurements",
        "/progress/report",
    ];

    private readonly Lock gate = new();
    private readonly TaskCompletionSource<WarmUpSummary> completed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource stopCts = new();
    private RequestDelegate? pipeline;
    private CancellationTokenRegistration startedRegistration;
    private Task runTask = Task.CompletedTask;
    private Task? stopTask;
    private bool stopped;

    public bool Enabled => config.GetValue("Startup:WarmUp", true);

    public Task<WarmUpSummary> WaitAsync(CancellationToken ct = default) => completed.Task.WaitAsync(ct);

    internal void Attach(RequestDelegate next) => pipeline = next;

    /// <summary>True only for an in-process request created by <see cref="StartupWarmUp"/>.</summary>
    internal static bool IsWarmUpRequest(HttpContext? context) =>
        context is not null && ReferenceEquals(context.Items[MarkerKey], MarkerKey);

    /// <summary>True only when the request carries both the in-process marker and the sentinel identity.</summary>
    internal static bool IsWarmUpUser(HttpContext? context) =>
        IsWarmUpRequest(context)
        && string.Equals(context!.User.FindFirstValue(ClaimTypes.NameIdentifier), UserId, StringComparison.Ordinal);

    /// <summary>
    /// In-memory onboarded profile for warm-up requests: Maintain with no sex/height/birth year or starting maintenance,
    /// so every warmed GET route stays strictly read-only.
    /// </summary>
    internal static UserProfile Profile(DateTimeOffset now) => new()
    {
        UserId = UserId,
        OnboardedAt = now,
    };

    internal static void RecordException(HttpContext context, Exception exception)
    {
        if (IsWarmUpRequest(context))
        {
            context.Items[ExceptionKey] = exception;
        }
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!Enabled)
        {
            completed.TrySetResult(WarmUpSummary.Skipped);
            return Task.CompletedTask;
        }

        startedRegistration = lifetime.ApplicationStarted.Register(() =>
        {
            lock (gate)
            {
                if (stopped)
                {
                    return;
                }

                runTask = Task.Run(() => RunSafeAsync(lifetime.ApplicationStopping, stopCts.Token));
            }
        });
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        lock (gate)
        {
            stopped = true;
            stopTask ??= StopOnceAsync(runTask, cancellationToken);
            return stopTask;
        }
    }

    private async Task StopOnceAsync(Task pending, CancellationToken cancellationToken)
    {
        startedRegistration.Dispose();
        await stopCts.CancelAsync();
        try
        {
            await pending.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Host shutdown cancelled or timed out while waiting for warm-up to exit.
        }
        finally
        {
            completed.TrySetResult(WarmUpSummary.Skipped);
            stopCts.Dispose();
        }
    }

    private async Task RunSafeAsync(CancellationToken appStopping, CancellationToken stopToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(appStopping, stopToken);
        var ct = linked.Token;
        var started = Stopwatch.GetTimestamp();
        var results = new List<WarmUpResult>(Paths.Count);
        try
        {
            if (pipeline is not { } next)
            {
                log.LogWarning("Startup warm-up skipped: request pipeline was not attached");
                completed.TrySetResult(WarmUpSummary.Skipped);
                return;
            }

            var cookieHeader = CreateAuthCookie();
            foreach (var path in Paths)
            {
                ct.ThrowIfCancellationRequested();
                results.Add(await WarmPathAsync(next, path, cookieHeader, ct));
            }

            await WarmDataDependentQueriesAsync(ct);

            var elapsedMs = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            var succeeded = results.Count(r => r.StatusCode == StatusCodes.Status200OK);
            if (succeeded == results.Count)
            {
                log.LogInformation("Startup warm-up: {Succeeded}/{Total} pages warmed in {Ms} ms", succeeded, results.Count, elapsedMs);
            }
            else
            {
                var failed = string.Join(", ", results.Where(r => r.StatusCode != StatusCodes.Status200OK).Select(r => $"{r.Path}={r.StatusCode}"));
                log.LogWarning("Startup warm-up: {Succeeded}/{Total} pages returned 200 in {Ms} ms ({Failed})", succeeded, results.Count, elapsedMs, failed);
            }

            completed.TrySetResult(new WarmUpSummary(Ran: true, ElapsedMs: elapsedMs, Results: results));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            var elapsedMs = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            log.LogInformation("Startup warm-up cancelled after {Count}/{Total} pages in {Ms} ms", results.Count, Paths.Count, elapsedMs);
            completed.TrySetResult(new WarmUpSummary(Ran: true, ElapsedMs: elapsedMs, Results: results));
        }
        catch (Exception ex)
        {
            var elapsedMs = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            log.LogWarning(ex, "Startup warm-up failed after {Ms} ms", elapsedMs);
            completed.TrySetResult(new WarmUpSummary(Ran: true, ElapsedMs: elapsedMs, Results: results));
        }
    }

    private string CreateAuthCookie()
    {
        var options = cookieOptions.Get(IdentityConstants.ApplicationScheme);
        var now = options.TimeProvider?.GetUtcNow() ?? time.GetUtcNow();
        var ticket = new AuthenticationTicket(
            CreatePrincipal(),
            new AuthenticationProperties { IssuedUtc = now, ExpiresUtc = now.AddMinutes(5) },
            IdentityConstants.ApplicationScheme);
        return $"{options.Cookie.Name}={options.TicketDataFormat.Protect(ticket)}";
    }

    private async Task<WarmUpResult> WarmPathAsync(RequestDelegate next, string path, string cookieHeader, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var body = new CountingNullStream();
            var http = new DefaultHttpContext
            {
                RequestServices = scope.ServiceProvider,
                ServiceScopeFactory = scopes,
                RequestAborted = ct,
            };
            http.Items[MarkerKey] = MarkerKey;
            http.Request.Method = HttpMethods.Get;
            http.Request.Scheme = Uri.UriSchemeHttps;
            http.Request.Host = new HostString("localhost");
            http.Request.Protocol = HttpProtocol.Http11;
            var queryIndex = path.IndexOf('?');
            http.Request.Path = queryIndex < 0 ? path : path[..queryIndex];
            if (queryIndex >= 0)
            {
                http.Request.QueryString = new QueryString(path[queryIndex..]);
            }

            http.Request.Headers.Cookie = cookieHeader;
            http.Connection.RemoteIpAddress = IPAddress.Loopback;
            http.Response.Body = body;

            accessor.HttpContext = http;
            try
            {
                await next(http);
            }
            finally
            {
                accessor.HttpContext = null;
            }

            ct.ThrowIfCancellationRequested();

            var elapsedMs = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if (http.Items[ExceptionKey] is Exception recorded)
            {
                log.LogWarning(recorded, "Startup warm-up route {Path} failed after {Ms} ms", path, elapsedMs);
                return new WarmUpResult(path, http.Response.StatusCode, body.Length, elapsedMs, recorded.GetType().Name);
            }

            return new WarmUpResult(path, http.Response.StatusCode, body.Length, elapsedMs);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var elapsedMs = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            log.LogWarning(ex, "Startup warm-up route {Path} failed after {Ms} ms", path, elapsedMs);
            return new WarmUpResult(path, StatusCodes.Status500InternalServerError, 0, elapsedMs, ex.GetType().Name);
        }
    }

    /// <summary>
    /// Compiles read-only queries that the warmed pages skip when the sentinel account has no rows (today's saved
    /// target snapshot, recent template history, exercise e1RM series, and passkey lookup) plus TargetDayValues JSON
    /// serialization. Writes nothing to the database.
    /// </summary>
    private async Task WarmDataDependentQueriesAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var http = new DefaultHttpContext
            {
                RequestServices = scope.ServiceProvider,
                ServiceScopeFactory = scopes,
                RequestAborted = ct,
                User = CreatePrincipal(),
            };
            http.Items[MarkerKey] = MarkerKey;

            accessor.HttpContext = http;
            try
            {
                var now = time.GetUtcNow();
                var profile = Profile(now);
                var today = UserClock.Today(now, profile.TimeZoneId);

                await scope.ServiceProvider.GetRequiredService<NutritionTargets>().StoredTargetDayAsync(today, ct);
                await scope.ServiceProvider.GetRequiredService<SessionService>().RecentTemplateHistoryAsync(NextWorkout.WeekdayWindowDays, ct);
                await scope.ServiceProvider.GetRequiredService<TrainingAnalytics>().E1rmSeriesAsync(0, ct);
                await scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>().GetPasskeysAsync(new AppUser { Id = UserId });

                var sampleTarget = GoalTargets.Calculate(2000, profile, 80m, today);
                TargetDayValues.Read(new TargetDayValues(2000, sampleTarget, 80m, GoalTargets.MinKcal(profile.Sex)).ToJson());

                // Precompile EF Core's per-entity change-tracker snapshot and key delegates purely in memory
                // (never saved; this scoped DbContext is discarded immediately).
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                db.Attach(profile);
                db.Attach(new AppUser { Id = UserId });
                db.Attach(new MaintenanceEstimate { Id = -1, UserId = UserId });
                db.Attach(new WorkoutTemplate { Id = -1, UserId = UserId });
                db.Attach(new TemplateExercise { Id = -1, TemplateId = -1, ExerciseId = -1 });
                db.Attach(new Exercise { Id = -1 });
                db.Attach(new WorkoutSession { Id = -1, UserId = UserId });
                db.ChangeTracker.DetectChanges();
                db.ChangeTracker.Clear();
            }
            finally
            {
                accessor.HttpContext = null;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Startup warm-up query precompilation failed");
        }
    }

    private static ClaimsPrincipal CreatePrincipal() =>
        new(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, UserId), new Claim(ClaimTypes.Name, UserId)],
            IdentityConstants.ApplicationScheme));

    private sealed class CountingNullStream : Stream
    {
        private long length;

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => length;
        public override long Position { get => length; set => throw new NotSupportedException(); }

        public override void Flush() { }
        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => length += count;
        public override void Write(ReadOnlySpan<byte> buffer) => length += buffer.Length;
        public override void WriteByte(byte value) => length++;

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            length += count;
            return Task.CompletedTask;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            length += buffer.Length;
            return ValueTask.CompletedTask;
        }
    }
}
