using System.Diagnostics;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Data.Seed;

/// <summary>
/// Everything the app does to its database before it serves or runs a command: migrations, the seeds and the one-off
/// corrections (SPEC 10), each with a log line for its time, and a failure logged before it stops the start.
/// </summary>
public static class StartupData
{
    public static async Task PrepareAsync(AppDbContext db, IConfiguration config, string contentRoot, ILogger log, CancellationToken ct)
    {
        var pending = (await StepAsync("migration check", log, async () => (await db.Database.GetPendingMigrationsAsync(ct)).ToList())).Result;
        var (_, migrateMs) = await StepAsync("migrations", log, async () =>
        {
            await db.Database.MigrateAsync(ct);
            return pending.Count;
        });
        log.LogInformation("Startup migrations: {Count} applied in {Ms} ms ({Names})", pending.Count, migrateMs, pending.Count == 0 ? "none pending" : string.Join(", ", pending));

        var (_, seedMs) = await StepAsync("seeds", log, async () =>
        {
            await ExerciseSeed.SeedAsync(db, ct);
            await UsdaSeed.SeedAsync(db, UsdaSeed.DefaultPath, ct);
            await BgFoodSeed.SeedAsync(db, BgFoodSeed.DefaultPath, ct);
            if (BgFoodSeed.DishesPath(config, contentRoot) is { } dishes)
            {
                if (File.Exists(dishes))
                {
                    await BgFoodSeed.SeedAsync(db, dishes, ct);
                }
                else
                {
                    log.LogWarning("Seed:DishesPath is set but {Path} doesn't exist; no dishes were seeded", dishes);
                }
            }

            return 0;
        });
        log.LogInformation("Startup seeds: checked in {Ms} ms", seedMs);

        var (fixups, fixupMs) = await StepAsync("fixups", log, () => DataFixups.RunAsync(db, ct));
        log.LogInformation(
            "Startup fixups: {Total} rows changed in {Ms} ms (reference foods {ReferenceFoods}, retired products {RetiredProducts}, portion weights {PortionWeights}, quick names {QuickNames}, HTML codes in names {HtmlNames}, mixed-script names {MixedScriptNames}, USDA names {UsdaNames}, product names {ProductNames}, reference fiber {ReferenceFiber}, recipe values {RecipeValues})",
            fixups.Total, fixupMs, fixups.ReferenceFoods, fixups.RetiredProducts, fixups.PortionWeights, fixups.QuickNames, fixups.HtmlNames, fixups.MixedScriptNames, fixups.UsdaNames, fixups.ProductNames, fixups.ReferenceFiber, fixups.RecipeValues);
    }

    /// <summary>
    /// Runs one step and times it. A failure is logged with its type and Postgres' code only, since a database message can
    /// quote a row's values, and goes on to stop the start as before.
    /// </summary>
    internal static async Task<(T Result, long Ms)> StepAsync<T>(string step, ILogger log, Func<Task<T>> work)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            var result = await work();
            return (result, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
        catch (Exception ex)
        {
            log.LogError("Startup {Step} failed after {Ms} ms: {ExceptionType}, SQLSTATE {SqlState}",
                step, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds, ex.GetType().Name,
                (ex as Npgsql.NpgsqlException ?? ex.InnerException as Npgsql.NpgsqlException)?.SqlState ?? "none");
            throw;
        }
    }
}
