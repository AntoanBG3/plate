using Microsoft.EntityFrameworkCore;
using Plate.Web.Data;

namespace Plate.Web.Features.Diagnostics;

/// <summary>
/// GET /health (SPEC 10): whether the app can reach its database, for a monitor without an account. The answer is one
/// word; why it failed is only in the log.
/// </summary>
public static class Health
{
    public const string Path = "/health";

    /// <summary>A database that takes longer than this counts as down.</summary>
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);

    public static void MapHealth(this IEndpointRouteBuilder routes) =>
        routes.MapGet(Path, CheckAsync).AllowAnonymous().RequireRateLimiting(RateLimits.Health);

    private static async Task<IResult> CheckAsync(HttpContext http, AppDbContext db, ILoggerFactory logs)
    {
        http.Response.Headers.CacheControl = "no-store";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted);
        timeout.CancelAfter(Timeout);
        try
        {
            await db.Database.ExecuteSqlRawAsync("SELECT 1", timeout.Token);
            return Results.Text("ok");
        }
        catch (Exception ex) when (!http.RequestAborted.IsCancellationRequested)
        {
            logs.CreateLogger(typeof(Health)).LogError(ex, "Health check failed: the database didn't answer");
            return Results.Text("unavailable", statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }
}
