using System.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using System.Text.Json.Serialization;
using Plate.Core.Text;
using Plate.Web.ViewModels;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Web.Data;
using Plate.Web.Features.Food;
using Plate.Web.Integrations;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Features.Feedback;

/// <summary>The result of parsing typed food: the rows to confirm and the run they are recorded under.</summary>
public record ParseOutcome(FoodParseResult Result, IReadOnlyList<ConfirmItem> Items, int? RunId);

public record ReviewDestination(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("date")] DateOnly Date,
    [property: JsonPropertyName("meal")] Meal Meal,
    [property: JsonPropertyName("warning")] LocalText? Warning = null);

/// <summary>One suggested row as stored in <see cref="ParseRun.Resolved"/>.</summary>
/// <param name="Proposed">The namer's answer as it came back, kept even when it was rejected.</param>
/// <param name="EstimateModel">The estimator model whose values the row has; null for a database food or the parser's own estimate.</param>
public record ResolvedRow(string Description, decimal Grams, Per100g Per100, int? FoodItemId, string? MatchedName, Confidence Confidence,
    IReadOnlyList<string> Notes, string? MatchModel, MatchTrace? Match, FoodName? Proposed = null, string? Status = null, bool Usual = false,
    [property: JsonPropertyName("typed")] string? Typed = null,
    [property: JsonPropertyName("state")] FoodState State = FoodState.NotApplicable,
    [property: JsonPropertyName("reviewNotes")] IReadOnlyList<LocalText>? ReviewNotes = null,
    [property: JsonPropertyName("review")] ReviewDestination? Review = null,
    [property: JsonPropertyName("count")] CountedAmount? Count = null,
    [property: JsonPropertyName("stateChoice")] StateChoice? Choice = null,
    [property: JsonPropertyName("estimateModel")] string? EstimateModel = null,
    [property: JsonPropertyName("amountGuessed")] bool AmountGuessed = false,
    [property: JsonPropertyName("liquid")] bool Liquid = false);

/// <summary>One submitted row as stored in <see cref="ParseRun.Saved"/>.</summary>
public record SavedRow(bool Included, string Description, decimal Grams, Per100g Per100, int? FoodItemId, ParseCorrection Corrections);

/// <summary>Updated values for one unmatched row after the background estimator finishes.</summary>
public record EstimatedRowUpdate(int Index, Per100g Per100, IReadOnlyList<LocalText> Notes, string? EstimateModel);

/// <summary>
/// Serializes concurrent background estimate requests for the same <see cref="ParseRun"/> so reloading Check foods
/// mid-estimate never fires a second estimator model call.
/// </summary>
public sealed class EstimateCoordinator
{
    private readonly Dictionary<int, Entry> entries = [];

    private sealed class Entry
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public int Waiters;
    }

    public async Task<T> RunAsync<T>(int runId, Func<Task<T>> work, CancellationToken ct)
    {
        Entry entry;
        lock (entries)
        {
            if (!entries.TryGetValue(runId, out entry!))
            {
                entries[runId] = entry = new Entry();
            }

            entry.Waiters++;
        }

        var entered = false;
        try
        {
            await entry.Gate.WaitAsync(ct);
            entered = true;
            return await work();
        }
        finally
        {
            if (entered)
            {
                entry.Gate.Release();
            }

            lock (entries)
            {
                entry.Waiters--;
                if (entry.Waiters == 0)
                {
                    entries.Remove(runId);
                    entry.Gate.Dispose();
                }
            }
        }
    }
}

/// <summary>
/// Parses typed food and records the run: what the parser and matcher suggested and, on confirm, what the user
/// saved and how it differs (SPEC 11). Recording never gets in the way of logging food.
/// </summary>
public class ParseRunService(AppDbContext db, ICurrentUser currentUser, IFoodParser parser, FoodMatcher matcher, IFoodNamer namer, TimeProvider time, ILogger<ParseRunService> log,
    IMemoryCache cache, RepeatLoggingService? repeat = null, IFoodEstimator? estimator = null, EstimateCoordinator? estimates = null, IMealPhotoReader? photos = null)
{
    public async Task<ConfirmViewModel> CreateReviewAsync(DateOnly date, Meal meal, string text, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        return await ReviewOfAsync(id, date, meal, text, await ParseAsync(text, ct, new ReviewDestination(id, date, meal), deferEstimate: true), fromPhoto: false, ct);
    }

    public async Task<bool> PhotosAvailableAsync(CancellationToken ct) => photos is not null && await photos.IsAvailableAsync(ct);

    /// <summary>
    /// Check foods for a photo of a meal (SPEC 6.10). The photo is only passed to the model, never kept; the run's text
    /// is what was seen on it, so "Edit text" can correct it in words.
    /// </summary>
    public async Task<ConfirmViewModel> CreatePhotoReviewAsync(DateOnly date, Meal meal, LabelImage photo, string? note, CancellationToken ct)
    {
        var reader = photos ?? throw new InvalidOperationException("No meal photo reader.");
        var id = Guid.NewGuid();
        var total = Stopwatch.StartNew();
        var result = await reader.ReadAsync(photo, note, ct);
        var text = MealPhotos.Describe(result.Items, Localization.Localizer.IsBulgarian, Plate.Core.Speech.Dictation.MaxTextLength);
        var outcome = await ResolveAsync(text, result, (int)total.ElapsedMilliseconds, total, ct, new ReviewDestination(id, date, meal), deferEstimate: true, fromPhoto: true);
        return await ReviewOfAsync(id, date, meal, text, outcome, fromPhoto: true, ct);
    }

    private async Task<ConfirmViewModel> ReviewOfAsync(Guid id, DateOnly date, Meal meal, string text, ParseOutcome outcome, bool fromPhoto, CancellationToken ct)
    {
        var (result, items, runId) = outcome;
        var pendingEstimate = runId is not null && estimator is not null
            && FoodEstimation.Needed(items, result.Items) && await estimator.IsEnabledAsync(ct);
        var draft = new ConfirmViewModel(date, meal, text, result.Model, items, result.Error, runId, id, PendingEstimate: pendingEstimate, FromPhoto: fromPhoto);
        // If best-effort recording failed, the user can still open and save the review.
        if (runId is null && items.Count > 0)
            cache.Set((currentUser.UserId, id), draft, TimeSpan.FromHours(12));
        return draft;
    }

    public async Task<ParseOutcome> ParseAsync(string text, CancellationToken ct, ReviewDestination? review = null, bool deferEstimate = false)
    {
        var total = Stopwatch.StartNew();
        var clock = Stopwatch.StartNew();
        var result = await RepeatedAsync(text, ct) ?? await parser.ParseAsync(text, ct);
        return await ResolveAsync(text, result, (int)clock.ElapsedMilliseconds, total, ct, review, deferEstimate, fromPhoto: false);
    }

    /// <summary>Matches, names and estimates what was read, and records the run.</summary>
    private async Task<ParseOutcome> ResolveAsync(string text, FoodParseResult result, int parserMs, Stopwatch total, CancellationToken ct, ReviewDestination? review, bool deferEstimate, bool fromPhoto)
    {
        var clock = Stopwatch.StartNew();
        var trace = new List<MatchTrace>();
        IReadOnlyList<ConfirmItem> items = [];
        var matchMs = 0;
        var nearby = new List<IReadOnlyList<NearbyFood>>();
        if (result.Items.Count > 0)
        {
            clock.Restart();
            items = await matcher.ResolveAsync(text, result.Items, ct, trace, nearby: nearby);
            matchMs = (int)clock.ElapsedMilliseconds;
        }

        // The namer names the rows matched to a database food and the estimator fills the rows with none, so neither
        // needs the other's answer and the user waits for the slower of the two, not both. When deferEstimate is true
        // (Check foods web flow), the estimator runs asynchronously after Check foods renders so the user isn't blocked.
        // Cached short names and already-short database names skip the model call (SPEC 6.1).
        var matched = items;
        var language = Localization.Localizer.IsBulgarian ? "bg" : "en";
        var (proposed, toName) = await PrepareNamingAsync(matched, language, ct);
        var naming = toName.Count > 0 ? TimedAsync(() => namer.NameAsync(toName.Select(x => x.Request).ToList(), ct)) : null;
        var estimating = !deferEstimate && estimator is not null && FoodEstimation.Needed(matched, result.Items)
            ? TimedAsync(() => FoodEstimation.ApplyAsync(estimator, text, result.Items, matched, nearby, ct))
            : null;
        if (naming is not null && estimating is not null)
        {
            await Task.WhenAll(naming, estimating);
        }

        var namerMs = 0;
        var newlyCached = new List<FoodShortName>();
        if (naming is not null)
        {
            var (names, ms) = await naming;
            namerMs = ms;
            for (var i = 0; i < toName.Count && names is not null; i++)
            {
                var answer = names.ElementAtOrDefault(i);
                foreach (var index in toName[i].Indices)
                {
                    proposed[index] = answer;
                }

                var sample = matched[toName[i].Indices[0]];
                if (sample.FoodItemId is { } fid && sample.MatchedName is { } sourceName
                    && FoodNaming.Accept(answer?.Name, sample.State) is { } shortName)
                {
                    newlyCached.Add(new FoodShortName
                    {
                        FoodItemId = fid,
                        Language = language,
                        SourceName = ShortNameKey(sourceName),
                        ShortName = shortName,
                        Status = FoodNaming.AcceptStatus(answer?.Status, sample.State),
                    });
                }
            }
        }

        int? estimateMs = null;
        if (estimating is not null)
        {
            (items, var ms) = await estimating;
            estimateMs = ms;
        }

        items = items.Select((item, n) => item with
        {
            Description = FoodNaming.Accept(proposed[n]?.Name, item.State) ?? item.Description,
            Status = FoodNaming.AcceptStatus(proposed[n]?.Status, item.State) ?? item.Status,
        }).ToList();

        if (newlyCached.Count > 0)
        {
            await CacheShortNamesAsync(newlyCached, ct);
        }

        var run = new ParseRun
        {
            UserId = currentUser.UserId ?? throw new InvalidOperationException("No signed-in user."),
            CreatedAt = time.GetUtcNow(),
            Text = text.Length > Plate.Core.Speech.Dictation.MaxTextLength ? text[..Plate.Core.Speech.Dictation.MaxTextLength] : text,
            FromPhoto = fromPhoto,
            AiModel = Trim(result.Model),
            // The decider that answered, even if the ranking kept every item; null when the ranking alone decided.
            MatchModel = Trim(trace.Select(t => t.DeciderModel).FirstOrDefault(m => m is not null) ?? items.Select(i => i.MatchModel).FirstOrDefault(m => m is not null)),
            ParserMs = parserMs,
            MatchMs = matchMs,
            NamerMs = namerMs,
            EstimateMs = estimateMs,
            TotalMs = (int)total.ElapsedMilliseconds,
            ParserError = result.Error is { } error ? Trim(error.ToString(), 500) : null,
            Parsed = FeedbackJson.Write(result.Items),
            Resolved = FeedbackJson.Write(items.Select((item, n) => new ResolvedRow(item.Description, item.Grams, item.Per100, item.FoodItemId,
                item.MatchedName, item.Confidence, item.Notes.Select(n => n.ToString()).ToList(), item.MatchModel, trace.ElementAtOrDefault(n), proposed[n], item.Status, item.Usual,
                item.Typed, item.State, item.Notes, n == 0 && review is not null ? review with { Warning = result.Error } : null, item.Count, item.Choice,
                item.EstimateModel, item.AmountGuessed, item.Liquid)).ToList()),
        };

        try
        {
            db.ParseRuns.Add(run);
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            // The parse itself worked; losing its record must not lose the user's food.
            log.LogWarning(ex, "Could not record a parse run.");
            db.Entry(run).State = EntityState.Detached;
            return new ParseOutcome(result, items, null);
        }

        if (deferEstimate && FoodEstimation.Needed(items, result.Items))
        {
            cache.Set(("estimate-nearby", currentUser.UserId, run.Id), nearby, TimeSpan.FromMinutes(15));
        }

        return new ParseOutcome(result, items, run.Id);
    }

    /// <summary>
    /// Reuses the parser's items from the account's latest confirmed run of the same normalized text when that run
    /// succeeded with the active parser model, had no corrections beyond a cooked/raw choice, and was not rated down.
    /// Food matching still runs fresh against the current database.
    /// </summary>
    private async Task<FoodParseResult?> RepeatedAsync(string text, CancellationToken ct)
    {
        if (parser is FakeFoodParser || text.Length > Plate.Core.Speech.Dictation.MaxTextLength)
        {
            return null;
        }

        var normalized = text.Replace("\r\n", "\n").Trim().ToLowerInvariant();
        if (normalized.Length == 0)
        {
            return null;
        }

        string? activeModel = null;
        if (parser is SwitchingFoodParser switching)
        {
            activeModel = Trim(await switching.ActiveModelAsync(ct));
            if (activeModel is null)
            {
                return null;
            }
        }

        // Inspect the newest confirmed or downvoted run for this text so a recent correction or thumbs-down
        // stops reuse instead of reaching back to an older clean run.
        var latest = await db.ParseRuns.AsNoTracking()
            .Where(r => !r.FromPhoto && r.Text.Replace("\r\n", "\n").Trim().ToLower() == normalized
                && (r.ConfirmedAt != null
                    || db.Feedback.Any(f => f.ParseRunId == r.Id && (f.Rating == FeedbackRating.Down || f.Reasons != ParseReason.None))))
            .OrderByDescending(r => r.CreatedAt)
            .ThenByDescending(r => r.Id)
            .Select(r => new
            {
                r.Parsed,
                r.AiModel,
                r.ParserError,
                r.ConfirmedAt,
                r.Corrections,
                RatedDown = db.Feedback.Any(f => f.ParseRunId == r.Id && (f.Rating == FeedbackRating.Down || f.Reasons != ParseReason.None)),
            })
            .FirstOrDefaultAsync(ct);

        if (latest is null
            || latest.ConfirmedAt is null
            || latest.ParserError is not null
            || latest.AiModel is null
            || latest.AiModel == FakeFoodParser.ModelName
            || (activeModel is not null && latest.AiModel != activeModel)
            || ParseCorrections.HasError(latest.Corrections)
            || latest.RatedDown)
        {
            return null;
        }

        try
        {
            var items = FeedbackJson.Read<List<ParsedFoodItem>>(latest.Parsed);
            if (items is not { Count: > 0 }
                || items.Any(i => string.IsNullOrEmpty(i.NameEn) || i.Estimated is null || FoodMath.Validate(i.Grams, i.Estimated) is not null))
            {
                return null;
            }

            return new FoodParseResult(items, null, latest.AiModel, null);
        }
        catch (System.Text.Json.JsonException ex)
        {
            log.LogWarning(ex, "Could not read a prior parse run for reuse.");
            return null;
        }
    }

    public Task<string?> SavedLocationAsync(Guid id, CancellationToken ct) =>
        db.FoodLogRequests.Where(r => r.RequestId == id).Select(r => r.Location).SingleOrDefaultAsync(ct);

    /// <summary>The typed text of one of this account's parses, so returning to edit from Check foods keeps it (SPEC 7).</summary>
    public async Task<string?> ReviewTextAsync(int? runId, Guid? draftId, CancellationToken ct)
    {
        if (runId is { } id)
        {
            return await db.ParseRuns.AsNoTracking().Where(r => r.Id == id).Select(r => r.Text).SingleOrDefaultAsync(ct);
        }

        return draftId is { } guid && cache.TryGetValue((currentUser.UserId, guid), out ConfirmViewModel? draft) ? draft?.Text : null;
    }

    public async Task<ConfirmViewModel?> ReviewAsync(int? runId, Guid id, CancellationToken ct)
    {
        if (runId is null) return cache.Get<ConfirmViewModel>((currentUser.UserId, id));
        var run = await db.ParseRuns.Where(r => r.Id == runId)
            .Select(r => new { r.Text, r.AiModel, r.Parsed, r.Resolved, r.EstimateMs, r.ConfirmedAt, r.FromPhoto }).SingleOrDefaultAsync(ct);
        var rows = FeedbackJson.Read<List<ResolvedRow>>(run?.Resolved);
        if (rows?.FirstOrDefault()?.Review is not { } destination || destination.Id != id) return null;
        var items = ToConfirmItems(rows);
        var parsed = FeedbackJson.Read<List<ParsedFoodItem>>(run!.Parsed) ?? [];
        var pendingEstimate = run.EstimateMs is null && run.ConfirmedAt is null && estimator is not null
            && FoodEstimation.Needed(items, parsed) && await estimator.IsEnabledAsync(ct);
        return new(destination.Date, destination.Meal, run.Text, run.AiModel, items, destination.Warning, runId, id, PendingEstimate: pendingEstimate, FromPhoto: run.FromPhoto);
    }

    /// <summary>
    /// Runs the food estimator asynchronously for unmatched rows on Check foods (SPEC 6.1 step 6), stores the updated
    /// values and <see cref="ParseRun.EstimateMs"/> on the run, and returns the updated unmatched rows. Idempotent: a
    /// reload or concurrent request never fires a second estimator call.
    /// </summary>
    public async Task<IReadOnlyList<EstimatedRowUpdate>?> EstimateReviewAsync(int runId, Guid id, CancellationToken ct)
    {
        Task<IReadOnlyList<EstimatedRowUpdate>?> Execute() => EstimateReviewCoreAsync(runId, id, ct);
        return estimates is null ? await Execute() : await estimates.RunAsync(runId, Execute, ct);
    }

    private async Task<IReadOnlyList<EstimatedRowUpdate>?> EstimateReviewCoreAsync(int runId, Guid id, CancellationToken ct)
    {
        var run = await db.ParseRuns.AsNoTracking().Where(r => r.Id == runId)
            .Select(r => new { r.Id, r.Text, r.Parsed, r.Resolved, r.EstimateMs, r.ConfirmedAt }).SingleOrDefaultAsync(ct);
        var rows = FeedbackJson.Read<List<ResolvedRow>>(run?.Resolved);
        if (run is null || rows?.FirstOrDefault()?.Review is not { } destination || destination.Id != id)
        {
            return null;
        }

        var items = ToConfirmItems(rows);
        var parsed = FeedbackJson.Read<List<ParsedFoodItem>>(run.Parsed) ?? [];
        if (run.ConfirmedAt is not null)
        {
            return [];
        }

        if (run.EstimateMs is not null || estimator is null || !FoodEstimation.Needed(items, parsed))
        {
            return UnmatchedUpdates(items);
        }

        var nearby = cache.TryGetValue(("estimate-nearby", currentUser.UserId, runId), out List<IReadOnlyList<NearbyFood>>? cachedNearby) && cachedNearby is not null
            ? cachedNearby
            : await LoadNearbyFromTraceAsync(rows, ct);
        var (updated, estimateMs) = await TimedAsync(() => FoodEstimation.ApplyAsync(estimator, run.Text, parsed, items, nearby, ct));
        var updatedRows = rows.Select((row, n) =>
        {
            var item = updated[n];
            return row with
            {
                Per100 = item.Per100,
                Notes = item.Notes.Select(note => note.ToString()).ToList(),
                ReviewNotes = item.Notes,
                EstimateModel = item.EstimateModel,
            };
        }).ToList();

        var resolvedJson = FeedbackJson.Write(updatedRows);
        await db.ParseRuns.Where(r => r.Id == runId && r.ConfirmedAt == null && r.EstimateMs == null)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Resolved, resolvedJson).SetProperty(r => r.EstimateMs, estimateMs), ct);
        cache.Remove(("estimate-nearby", currentUser.UserId, runId));
        return UnmatchedUpdates(updated);
    }

    private static List<ConfirmItem> ToConfirmItems(IReadOnlyList<ResolvedRow> rows) =>
        rows.Select(r => new ConfirmItem(r.Description, r.Grams, r.Per100, r.FoodItemId,
            r.MatchedName, r.Confidence, r.ReviewNotes ?? [], r.MatchModel, r.Typed ?? "", r.State,
            Status: r.Status, Usual: r.Usual, Count: r.Count, Choice: r.Choice, EstimateModel: r.EstimateModel, AmountGuessed: r.AmountGuessed,
            Liquid: r.Liquid)).ToList();

    private static List<EstimatedRowUpdate> UnmatchedUpdates(IReadOnlyList<ConfirmItem> items) =>
        items.Select((item, n) => (item, n))
            .Where(x => x.item.FoodItemId is null && x.item.Confidence == Confidence.Low)
            .Select(x => new EstimatedRowUpdate(x.n, x.item.Per100, x.item.Notes, x.item.EstimateModel))
            .ToList();

    private async Task<List<IReadOnlyList<NearbyFood>>> LoadNearbyFromTraceAsync(IReadOnlyList<ResolvedRow> rows, CancellationToken ct)
    {
        var ids = rows.SelectMany(r => r.Match?.Top ?? []).Select(t => t.Id).Distinct().ToList();
        var foods = ids.Count == 0
            ? new Dictionary<int, FoodItem>()
            : await db.FoodItems.AsNoTracking().Where(f => ids.Contains(f.Id)).ToDictionaryAsync(f => f.Id, ct);
        return rows.Select(r => (IReadOnlyList<NearbyFood>)(r.Match?.Top ?? [])
            .Select(t => foods.TryGetValue(t.Id, out var f) ? new NearbyFood(Localization.FoodNames.DisplayName(f), f.Per100()) : null)
            .OfType<NearbyFood>().ToList()).ToList();
    }

    private static async Task<(T Value, int Ms)> TimedAsync<T>(Func<Task<T>> work)
    {
        var clock = Stopwatch.StartNew();
        var value = await work();
        return (value, (int)clock.ElapsedMilliseconds);
    }

    private sealed record PendingName(NameRequest Request, List<int> Indices);

    /// <summary>
    /// Short names and statuses for the rows matched to a database food, by row (null where there is none). A database
    /// name is already on the row, so a failed or missing name changes nothing.
    /// </summary>
    private async Task<(FoodName?[] Proposed, List<PendingName> ToName)> PrepareNamingAsync(IReadOnlyList<ConfirmItem> items, string language, CancellationToken ct)
    {
        var proposed = new FoodName?[items.Count];
        var foodIds = items.Select(i => i.FoodItemId).OfType<int>().Distinct().ToList();
        var cached = foodIds.Count == 0
            ? new Dictionary<int, FoodShortName>()
            : await db.FoodShortNames.AsNoTracking()
                .Where(x => foodIds.Contains(x.FoodItemId) && x.Language == language)
                .ToDictionaryAsync(x => x.FoodItemId, ct);

        var toName = new List<PendingName>();
        var pendingByFood = new Dictionary<int, PendingName>();
        for (var n = 0; n < items.Count; n++)
        {
            var item = items[n];
            if (item.MatchedName is not { } dbName)
            {
                continue;
            }

            if (item.FoodItemId is { } fid && cached.TryGetValue(fid, out var hit)
                && string.Equals(hit.SourceName, ShortNameKey(dbName), StringComparison.Ordinal))
            {
                proposed[n] = new FoodName(hit.ShortName, hit.Status);
                continue;
            }

            if (!FoodNaming.NeedsShortening(dbName))
            {
                continue;
            }

            if (item.FoodItemId is { } id && pendingByFood.TryGetValue(id, out var existing))
            {
                existing.Indices.Add(n);
                continue;
            }

            var pending = new PendingName(new NameRequest(item.Typed, dbName, item.MatchedNameEn, item.State), [n]);
            toName.Add(pending);
            if (item.FoodItemId is { } key)
            {
                pendingByFood[key] = pending;
            }
        }

        return (proposed, toName);
    }

    internal static string ShortNameKey(string sourceName) => sourceName.Length > 200 ? sourceName[..200] : sourceName;

    internal static Task UpsertShortNameAsync(AppDbContext db, FoodShortName entry, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"""
            INSERT INTO "FoodShortNames" ("FoodItemId", "Language", "SourceName", "ShortName", "Status")
            VALUES ({entry.FoodItemId}, {entry.Language}, {entry.SourceName}, {entry.ShortName}, {entry.Status})
            ON CONFLICT ("FoodItemId", "Language") DO UPDATE
            SET "SourceName" = EXCLUDED."SourceName",
                "ShortName" = EXCLUDED."ShortName",
                "Status" = EXCLUDED."Status"
            """, ct);

    private async Task CacheShortNamesAsync(IReadOnlyList<FoodShortName> entries, CancellationToken ct)
    {
        try
        {
            foreach (var entry in entries)
            {
                await UpsertShortNameAsync(db, entry, ct);
            }
        }
        catch (Exception ex) when (ex is DbUpdateException or Npgsql.NpgsqlException)
        {
            log.LogWarning(ex, "Could not cache shortened food names.");
        }
    }

    /// <summary>
    /// Stores what was saved for a run and its corrections. Returns the run id to link the new entries to, or null
    /// when the run is missing or someone else's. An already-confirmed run returns its original id.
    /// </summary>
    public async Task<int?> ConfirmAsync(int? runId, IReadOnlyList<SavedItem> saved, CancellationToken ct)
    {
        if (runId is not { } id || await db.ParseRuns.FirstOrDefaultAsync(r => r.Id == id, ct) is not { } run)
        {
            return null;
        }

        if (run.ConfirmedAt is not null)
        {
            return run.Id;
        }

        var suggested = (FeedbackJson.Read<List<ResolvedRow>>(run.Resolved) ?? [])
            .Select(r => new SuggestedItem(r.Description, r.Grams, r.Per100, r.FoodItemId,
                AlternateStateFoodItemId: r.Choice?.Other.Id, AlternateStatePer100: r.Choice?.Other.Per100))
            .ToList();
        var corrections = ParseCorrections.PerItem(suggested, saved);
        run.Saved = FeedbackJson.Write(saved.Take(suggested.Count)
            .Select((s, n) => new SavedRow(s.Included, s.Description, s.Grams, s.Per100, s.FoodItemId, corrections[n]))
            .ToList());
        run.Corrections = ParseCorrections.Overall(corrections);
        run.ConfirmedAt = time.GetUtcNow();
        return run.Id;
    }

    /// <summary>How a run's foods were logged, for the daily totals; null when the entries' source says it.</summary>
    public async Task<string?> FeatureAsync(int? runId, CancellationToken ct) =>
        runId is { } id && await db.ParseRuns.AnyAsync(r => r.Id == id && r.FromPhoto, ct) ? Counting.FoodFeatures.Photo : null;

    /// <summary>
    /// Remembers the food saved for each typed name (SPEC 6.1, usual foods), from the run's parsed names. Without a run
    /// (missing or someone else's) there are no typed names, so nothing is remembered; nor for a photo, whose names are the
    /// model's: turkey it took for chicken would make a typed "chicken" mean turkey. It runs after the food is saved,
    /// so any failure is logged and dropped: an error here would show an error page for food already logged.
    /// </summary>
    public async Task RememberAsync(int? runId, IReadOnlyList<SavedItem> saved, CancellationToken ct)
    {
        try
        {
            if (repeat is null || runId is not { } id)
            {
                return;
            }

            // ConfirmAsync has usually just loaded the run (through the owner filter) in this context; reuse it.
            var run = db.ParseRuns.Local.FirstOrDefault(r => r.Id == id) ?? await db.ParseRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
            if (run is null || run.FromPhoto)
            {
                return;
            }

            var parsed = FeedbackJson.Read<List<ParsedFoodItem>>(run.Parsed) ?? [];
            var resolved = FeedbackJson.Read<List<ResolvedRow>>(run.Resolved) ?? [];
            var pairs = saved.Take(parsed.Count)
                .Select((s, n) => (Saved: s, Typed: parsed[n].NameOriginal, Suggested: resolved.ElementAtOrDefault(n)))
                .Where(x => x.Saved.Included && x.Saved.FoodItemId is not null && !Unconfirmed(x.Suggested, x.Saved.FoodItemId))
                .Select(x => (x.Typed, x.Saved.FoodItemId!.Value))
                .ToList();
            await repeat.RememberAsync(pairs, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "Could not remember usual foods.");
        }
    }

    /// <summary>
    /// After an entry's food was changed on its page (SPEC 7): the words typed for that entry's row now mean the new food,
    /// as picking another food on the review would have done. The row is the saved one that had the old food, under this
    /// entry's name when several did; without a run, or with no such row, nothing is remembered. Like confirming, a failure is logged and dropped.
    /// </summary>
    public async Task RememberChangedFoodAsync(int? runId, int? oldFoodItemId, string oldDescription, int newFoodItemId, CancellationToken ct, FoodLogEntry? entry = null)
    {
        try
        {
            if (repeat is null || runId is not { } id)
            {
                return;
            }

            var run = await db.ParseRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
            if (run is null || run.FromPhoto)
            {
                return;
            }

            var parsed = FeedbackJson.Read<List<ParsedFoodItem>>(run.Parsed) ?? [];
            var saved = FeedbackJson.Read<List<SavedRow>>(run.Saved) ?? [];
            // Several rows can share the old food (or none, for estimates): the one saved under this entry's name wins.
            var rows = Enumerable.Range(0, saved.Count).Where(i => saved[i].Included && saved[i].FoodItemId == oldFoodItemId).ToList();
            var n = entry?.ParseItemIndex ?? rows.Cast<int?>().FirstOrDefault(i => string.Equals(saved[i!.Value].Description.Trim(), oldDescription.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? rows.Cast<int?>().FirstOrDefault() ?? -1;
            if (n >= 0 && n < parsed.Count)
            {
                if (entry is not null && entry.ParseItemIndex is null)
                {
                    entry.ParseItemIndex = n;
                    await db.SaveChangesAsync(ct);
                }
                await repeat.RememberAsync([(parsed[n].NameOriginal, newFoodItemId)], ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "Could not remember usual foods.");
        }
    }

    /// <summary>
    /// A row saved on the food the app suggested while it marked it "Check this" (Medium confidence): the app was unsure
    /// and the user didn't choose, so it says nothing about what these words mean. Remembered, it would come back as
    /// "Your usual" without the warning (QA 2026-11-24: "кафе с мляко" as a sweetened bottled coffee).
    /// </summary>
    internal static bool Unconfirmed(ResolvedRow? suggested, int? savedFoodItemId) =>
        suggested is { Confidence: Confidence.Medium, Usual: false } && suggested.FoodItemId == savedFoodItemId;

    private static string? Trim(string? value, int max = 100) => value is { Length: > 0 } v && v.Length > max ? v[..max] : value;
}
