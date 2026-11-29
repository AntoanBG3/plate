using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Web.Data;
using Plate.Web.Integrations;

namespace Plate.Web.Features.Admin;

public sealed record WarmNamesOptions(
    IReadOnlyList<string> Languages,
    int BatchSize = 40,
    int Concurrency = 6,
    int? Limit = null,
    bool DryRun = false);

public sealed record WarmNamesResult(
    string? Model,
    string? Effort,
    IReadOnlyDictionary<string, int> PendingByLanguage,
    int Cached,
    int Rejected,
    int FailedBatches,
    int BatchesRun,
    int InputTokens,
    int OutputTokens,
    decimal CostUsd);

/// <summary>
/// Pre-populates <see cref="FoodShortName"/> for shared library foods whose names trigger
/// <see cref="FoodNaming.NeedsShortening"/>, using the configured parser model in resumable batches.
/// </summary>
public class FoodShortNameWarmer(
    AppDbContext db,
    IServiceScopeFactory scopes,
    OpenRouterSettings settings,
    OpenRouterFoodNamer namer)
{
    private static readonly TimeSpan BatchTimeout = TimeSpan.FromSeconds(50);

    private sealed record PendingFood(int FoodItemId, string Language, string SourceName, NameRequest Request, FoodState State);

    public async Task<WarmNamesResult> WarmAsync(WarmNamesOptions options, Action<string>? progress, CancellationToken ct)
    {
        if (options.BatchSize is < 1 or > 100)
        {
            throw new ValidationException("Batch size must be between 1 and 100.");
        }

        if (options.Concurrency is < 1 or > 12)
        {
            throw new ValidationException("Concurrency must be between 1 and 12.");
        }

        if (options.Limit is <= 0)
        {
            throw new ValidationException("Limit must be positive.");
        }

        var shared = await db.FoodItems
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(f => f.OwnerUserId == null)
            .OrderBy(f => f.Id)
            .Select(f => new { f.Id, f.Name, f.NameBg })
            .ToListAsync(ct);

        var pendingByLanguage = new Dictionary<string, int>(StringComparer.Ordinal);
        var queue = new List<PendingFood>();
        var remainingLimit = options.Limit;

        foreach (var language in options.Languages)
        {
            var existing = await db.FoodShortNames
                .AsNoTracking()
                .Where(x => x.Language == language)
                .ToDictionaryAsync(x => x.FoodItemId, x => x.SourceName, ct);

            var langPending = new List<PendingFood>();
            foreach (var food in shared)
            {
                var dbName = language == "bg" && !string.IsNullOrEmpty(food.NameBg) ? food.NameBg : food.Name;
                if (!FoodNaming.NeedsShortening(dbName))
                {
                    continue;
                }

                var sourceName = dbName.Length > 200 ? dbName[..200] : dbName;
                if (existing.TryGetValue(food.Id, out var cachedSource) && string.Equals(cachedSource, sourceName, StringComparison.Ordinal))
                {
                    continue;
                }

                var enName = dbName == food.Name ? null : food.Name;
                var state = FoodStates.FromName(food.Name, food.NameBg);
                langPending.Add(new PendingFood(food.Id, language, sourceName, new NameRequest("", dbName, enName, state), state));
            }

            pendingByLanguage[language] = langPending.Count;
            if (remainingLimit is { } cap)
            {
                if (cap <= 0)
                {
                    continue;
                }

                var take = Math.Min(cap, langPending.Count);
                queue.AddRange(langPending.Take(take));
                remainingLimit = cap - take;
            }
            else
            {
                queue.AddRange(langPending);
            }
        }

        var model = await settings.GetModelAsync(AiTask.Parser, ct);
        var effort = await settings.GetEffortAsync(AiTask.Parser, ct);

        if (options.DryRun || queue.Count == 0)
        {
            return new WarmNamesResult(model, effort, pendingByLanguage, 0, 0, 0, 0, 0, 0, 0m);
        }

        var key = await settings.GetKeyAsync(ct);
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new ValidationException("OpenRouter API key is not configured.");
        }

        var batches = queue
            .GroupBy(x => x.Language)
            .SelectMany(g => g.Chunk(options.BatchSize).Select(chunk => (Language: g.Key, Items: (IReadOnlyList<PendingFood>)chunk)))
            .ToList();

        var totalItems = queue.Count;
        var cachedCount = 0;
        var rejectedCount = 0;
        var failedBatches = 0;
        var batchesRun = 0;
        var processedItems = 0;
        var inputTokens = 0;
        var outputTokens = 0;
        var costUsd = 0m;
        var gate = new Lock();
        using var sem = new SemaphoreSlim(options.Concurrency);

        var tasks = batches.Select(async batch =>
        {
            await sem.WaitAsync(ct);
            try
            {
                var requests = batch.Items.Select(x => x.Request).ToList();
                var result = await namer.NameBatchAsync(requests, key, model, ct, effort, batch.Language, BatchTimeout);
                if (result.Failed && !ct.IsCancellationRequested)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), ct);
                    result = await namer.NameBatchAsync(requests, key, model, ct, effort, batch.Language, BatchTimeout);
                }

                var batchCached = 0;
                var batchRejected = 0;
                if (!result.Failed && result.Names is { } names)
                {
                    var toSave = new List<FoodShortName>(batch.Items.Count);
                    for (var i = 0; i < batch.Items.Count; i++)
                    {
                        var item = batch.Items[i];
                        var answer = names.ElementAtOrDefault(i);
                        if (FoodNaming.Accept(answer?.Name, item.State) is { } shortName)
                        {
                            toSave.Add(new FoodShortName
                            {
                                FoodItemId = item.FoodItemId,
                                Language = item.Language,
                                SourceName = item.SourceName,
                                ShortName = shortName,
                                Status = FoodNaming.AcceptStatus(answer?.Status, item.State),
                            });
                            batchCached++;
                        }
                        else
                        {
                            batchRejected++;
                        }
                    }

                    if (toSave.Count > 0)
                    {
                        await SaveBatchAsync(toSave, ct);
                    }
                }

                string? line = null;
                lock (gate)
                {
                    batchesRun++;
                    processedItems += batch.Items.Count;
                    inputTokens += result.InputTokens;
                    outputTokens += result.OutputTokens;
                    costUsd += result.Cost ?? 0m;
                    if (result.Failed)
                    {
                        failedBatches++;
                    }
                    else
                    {
                        cachedCount += batchCached;
                        rejectedCount += batchRejected;
                    }

                    if (progress is not null)
                    {
                        line = string.Format(
                            CultureInfo.InvariantCulture,
                            "[{0} {1}/{2}] cached={3} rejected={4} failed={5} cost=${6:0.0000}",
                            batch.Language, processedItems, totalItems, cachedCount, rejectedCount, failedBatches, costUsd);
                    }
                }

                if (line is not null)
                {
                    progress!(line);
                }
            }
            finally
            {
                sem.Release();
            }
        });

        await Task.WhenAll(tasks);
        return new WarmNamesResult(model, effort, pendingByLanguage, cachedCount, rejectedCount, failedBatches, batchesRun, inputTokens, outputTokens, costUsd);
    }

    private async Task SaveBatchAsync(IReadOnlyList<FoodShortName> entries, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var batchDb = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var tx = await batchDb.Database.BeginTransactionAsync(ct);
        foreach (var entry in entries)
        {
            await batchDb.Database.ExecuteSqlAsync($"""
                INSERT INTO "FoodShortNames" ("FoodItemId", "Language", "SourceName", "ShortName", "Status")
                VALUES ({entry.FoodItemId}, {entry.Language}, {entry.SourceName}, {entry.ShortName}, {entry.Status})
                ON CONFLICT ("FoodItemId", "Language") DO UPDATE
                SET "SourceName" = EXCLUDED."SourceName",
                    "ShortName" = EXCLUDED."ShortName",
                    "Status" = EXCLUDED."Status"
                """, ct);
        }

        await tx.CommitAsync(ct);
    }
}
