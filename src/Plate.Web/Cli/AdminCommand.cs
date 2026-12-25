using System.Globalization;
using Plate.Web.Features;
using Plate.Web.Features.Admin;
using Plate.Web.Features.Food;
using Plate.Web.Features.Counting;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Cli;

/// <summary>
/// <c>dotnet Plate.Web.dll admin audit [--since 30d] [--json]</c>,
/// <c>admin totals [--days 30] [--json]</c>, <c>admin refresh-barcode &lt;code&gt;</c>, <c>admin fill-categories</c>, and
/// <c>admin warm-names [--lang en|bg|all] [--batch 40] [--concurrency 6] [--limit N] [--dry-run]</c> (SPEC 12).
/// </summary>
public static class AdminCommand
{
    public const string Name = "admin";

    private const int AuditLimit = 500;

    public static async Task<int> RunAsync(IServiceProvider services, string[] args, TextWriter? output = null)
    {
        var o = output ?? Console.Out;
        var rest = args.Skip(1).ToArray();
        if (rest is ["refresh-barcode", var code])
        {
            return await RefreshBarcodeAsync(services, code, o);
        }

        if (rest is ["fill-categories"])
        {
            return await FillCategoriesAsync(services, o);
        }

        if (rest is ["warm-names", ..])
        {
            return await WarmNamesAsync(services, rest.Skip(1).ToArray(), o);
        }

        if (rest is ["totals", ..])
        {
            return await TotalsAsync(services, rest, o);
        }

        if (rest is not ["audit", ..])
        {
            Console.Error.WriteLine("Usage: admin audit [--since 30d|<date>] [--json] | admin totals [--days 30] [--json] | admin refresh-barcode <code> | admin fill-categories | admin warm-names [--lang en|bg|all] [--batch 40] [--concurrency 6] [--limit N] [--dry-run]");
            return 2;
        }

        DateTimeOffset since;
        try
        {
            since = Features.Feedback.TimeWindow.Since(CliArgs.Option(rest, "--since"), TimeSpan.FromDays(30), DateTimeOffset.UtcNow)!.Value;
        }
        catch (FormatException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }

        using var scope = services.CreateScope();
        var entries = await scope.ServiceProvider.GetRequiredService<AdminAuditLog>().RecentAsync(since, AuditLimit + 1, CancellationToken.None);
        if (entries.Count > AuditLimit)
        {
            entries.RemoveAt(AuditLimit);
            Console.Error.WriteLine($"Only the newest {AuditLimit} entries are shown; use a shorter --since for the rest.");
        }

        if (rest.Contains("--json"))
        {
            FeedbackCommand.WriteJson(o, entries);
            return 0;
        }

        foreach (var e in entries)
        {
            o.WriteLine(string.Join("  ", new[]
            {
                e.At.ToUniversalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + "Z",
                e.Via.ToString().ToLowerInvariant(),
                e.Action,
                e.Target,
                e.Detail,
                e.Ip,
            }.Where(s => !string.IsNullOrEmpty(s))));
        }

        o.WriteLine($"{entries.Count} entries.");
        return 0;
    }

    /// <summary>The anonymous daily totals of the last days, today (UTC) included, newest day first (SPEC 11).</summary>
    private static async Task<int> TotalsAsync(IServiceProvider services, string[] opts, TextWriter o)
    {
        var days = 30;
        if (opts.Contains("--days") && (!int.TryParse(CliArgs.Option(opts, "--days"), NumberStyles.None, CultureInfo.InvariantCulture, out days) || days is < 1 or > 400))
        {
            Console.Error.WriteLine("--days must be a whole number from 1 to 400.");
            return 2;
        }

        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Data.AppDbContext>();
        var today = DateOnly.FromDateTime(scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime);
        var from = today.AddDays(1 - days);
        var totals = (await db.DailyTotals.AsNoTracking().Where(t => t.Day >= from).ToListAsync(CancellationToken.None))
            .OrderByDescending(t => t.Day).ThenBy(t => t.Kind).ThenByDescending(t => t.Count).ThenBy(t => t.Name, StringComparer.Ordinal)
            .ToList();
        if (!services.GetRequiredService<DailyTotals>().Enabled)
        {
            Console.Error.WriteLine("Daily totals are off (DAILY_TOTALS=false); these were counted before.");
        }

        if (opts.Contains("--json"))
        {
            FeedbackCommand.WriteJson(o, totals);
            return 0;
        }

        foreach (var day in totals.GroupBy(t => t.Day))
        {
            o.WriteLine(day.Key.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            foreach (var t in day)
            {
                var line = string.Create(CultureInfo.InvariantCulture, $"  {t.Kind.ToString().ToLowerInvariant(),-8}  {t.Name}  {t.Count}");
                if (t.Kind is Core.Domain.TotalKind.External or Core.Domain.TotalKind.Ai)
                {
                    line += string.Create(CultureInfo.InvariantCulture, $"  {t.Failures} failed  {t.DurationMs} ms in all");
                }

                if (t.Kind == Core.Domain.TotalKind.Ai)
                {
                    line += string.Create(CultureInfo.InvariantCulture, $"  ${t.Cost:0.0000}");
                }

                o.WriteLine(line);
            }
        }

        o.WriteLine($"{totals.Count} totals over {days} days (UTC).");
        return 0;
    }

    private static async Task<int> RefreshBarcodeAsync(IServiceProvider services, string code, TextWriter o)
    {
        using var scope = services.CreateScope();
        var foods = scope.ServiceProvider.GetRequiredService<FoodItemService>();
        var audit = scope.ServiceProvider.GetRequiredService<AdminAuditLog>();
        BarcodeRefreshResult result;
        try
        {
            result = await foods.RefreshOpenFoodFactsAsync(code, CancellationToken.None);
        }
        catch (ValidationException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }

        if (!result.Updated || result.Item is not { } item)
        {
            Console.Error.WriteLine($"Open Food Facts returned {result.Status} for {code}.");
            return 1;
        }

        var before = string.IsNullOrEmpty(result.OldName) ? "(new)" : $"{result.OldName}{(result.OldNameBg is null ? "" : $" / {result.OldNameBg}")}";
        var after = $"{item.Name}{(item.NameBg is null ? "" : $" / {item.NameBg}")}";
        await audit.WriteAsync(AuditActions.BarcodeRefresh, item.Barcode ?? code, $"{before} -> {after}", CancellationToken.None);
        o.WriteLine($"Refreshed #{item.Id} ({item.Barcode}): {before} -> {after}");
        return 0;
    }

    /// <summary>Gives the products scanned before there were categories theirs. Open Food Facts allows 100 products a minute.</summary>
    private static async Task<int> FillCategoriesAsync(IServiceProvider services, TextWriter o)
    {
        using var scope = services.CreateScope();
        var result = await scope.ServiceProvider.GetRequiredService<FoodItemService>().FillCategoriesAsync(TimeSpan.FromMilliseconds(700), CancellationToken.None);
        var summary = $"{result.Missing} products without a category: asked about {result.Asked}, filled in {result.Filled}.";
        if (result.Filled > 0)
        {
            await scope.ServiceProvider.GetRequiredService<AdminAuditLog>().WriteAsync(AuditActions.CategoryFill, null, summary, CancellationToken.None);
        }

        o.WriteLine(summary);
        if (result.RateLimited)
        {
            Console.Error.WriteLine("Open Food Facts is limiting requests. Run it again in a few minutes for the rest.");
            return 1;
        }

        return 0;
    }

    private static async Task<int> WarmNamesAsync(IServiceProvider services, string[] opts, TextWriter o)
    {
        var langArg = (CliArgs.Option(opts, "--lang") ?? "all").ToLowerInvariant();
        IReadOnlyList<string> languages = langArg switch
        {
            "en" => ["en"],
            "bg" => ["bg"],
            "all" => ["en", "bg"],
            _ => [],
        };
        if (languages.Count == 0)
        {
            Console.Error.WriteLine("--lang must be en, bg, or all.");
            return 2;
        }

        var batch = 40;
        if (CliArgs.Option(opts, "--batch") is { } batchText && !int.TryParse(batchText, NumberStyles.Integer, CultureInfo.InvariantCulture, out batch))
        {
            Console.Error.WriteLine("--batch must be a whole number.");
            return 2;
        }

        var concurrency = 6;
        if (CliArgs.Option(opts, "--concurrency") is { } concText && !int.TryParse(concText, NumberStyles.Integer, CultureInfo.InvariantCulture, out concurrency))
        {
            Console.Error.WriteLine("--concurrency must be a whole number.");
            return 2;
        }

        int? limit = null;
        if (CliArgs.Option(opts, "--limit") is { } limitText)
        {
            if (!int.TryParse(limitText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedLimit))
            {
                Console.Error.WriteLine("--limit must be a whole number.");
                return 2;
            }

            limit = parsedLimit;
        }

        var dryRun = opts.Contains("--dry-run");
        using var scope = services.CreateScope();
        var warmer = scope.ServiceProvider.GetRequiredService<FoodShortNameWarmer>();
        var audit = scope.ServiceProvider.GetRequiredService<AdminAuditLog>();

        WarmNamesResult result;
        try
        {
            result = await warmer.WarmAsync(
                new WarmNamesOptions(languages, batch, concurrency, limit, dryRun),
                line => o.WriteLine(line),
                CancellationToken.None);
        }
        catch (ValidationException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }

        var counts = string.Join(", ", result.PendingByLanguage.Select(kv => $"{kv.Key}: {kv.Value}"));
        if (dryRun)
        {
            o.WriteLine($"Dry run ({result.Model}, effort {result.Effort ?? "default"}): pending {counts}.");
            return 0;
        }

        var summary = string.Format(
            CultureInfo.InvariantCulture,
            "{0} ({1}): cached {2}, rejected {3}, failed batches {4}/{5}, {6} in / {7} out tokens, ${8:0.0000}",
            result.Model, result.Effort ?? "default", result.Cached, result.Rejected, result.FailedBatches, result.BatchesRun,
            result.InputTokens, result.OutputTokens, result.CostUsd);
        if (result.Cached > 0)
        {
            await audit.WriteAsync(AuditActions.WarmShortNames, langArg, summary, CancellationToken.None);
        }

        o.WriteLine($"Pending before run: {counts}.");
        o.WriteLine(summary);
        return result.FailedBatches > 0 ? 1 : 0;
    }
}
