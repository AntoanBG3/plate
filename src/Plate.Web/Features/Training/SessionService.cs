using Plate.Core.Domain;
using Plate.Core.Training;
using Plate.Web.Data;
using Plate.Web.Features.Profile;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Plate.Web.Features.Training;

/// <param name="Reps">Repetitions, or seconds in a timed exercise: the phone sends one number and the session exercise says which.</param>
public record LogSetInput(
    Guid ClientId,
    int SessionExerciseId,
    decimal WeightKg,
    int Reps,
    decimal? Rpe,
    bool IsWarmup,
    DateTimeOffset? CompletedAt, int? RepsRight = null);

public record SessionSummary(WorkoutSession Session, TimeSpan Duration, int WorkingSets);

public record HistoryItem(int Id, string Name, DateTimeOffset StartedAt, DateTimeOffset? EndedAt, int WorkingSets, int? TemplateId = null);

public class SessionService(AppDbContext db, ICurrentUser currentUser, ProfileLookup profiles, TimeProvider time)
{
    public Task<WorkoutSession?> GetActiveAsync(CancellationToken ct) =>
        db.Sessions.Include(s => s.Template).SingleOrDefaultAsync(s => s.EndedAt == null, ct);

    /// <summary>
    /// Returns the note from the latest finished session of the same template before this session, if any.
    /// Scoped to the signed-in account by the global query filter on Sessions.
    /// </summary>
    public async Task<string?> LastTemplateNoteAsync(WorkoutSession session, CancellationToken ct)
    {
        if (session.TemplateId is not { } templateId)
        {
            return null;
        }

        var note = await db.Sessions
            .Where(s => s.TemplateId == templateId
                && s.Id != session.Id
                && s.EndedAt != null
                && (s.StartedAt < session.StartedAt || (s.StartedAt == session.StartedAt && s.Id < session.Id)))
            .OrderByDescending(s => s.EndedAt)
            .ThenByDescending(s => s.Id)
            .Select(s => s.Notes)
            .FirstOrDefaultAsync(ct);

        return string.IsNullOrWhiteSpace(note) ? null : note.Trim();
    }

    public async Task<WorkoutSession> GetAsync(int id, CancellationToken ct) =>
        await db.Sessions
            .Include(s => s.Template)
            .Include(s => s.Exercises.OrderBy(e => e.SortOrder)).ThenInclude(e => e.Exercise)
            .Include(s => s.Exercises).ThenInclude(e => e.Sets.OrderBy(x => x.IsWarmup ? 0 : 1).ThenBy(x => x.SetNumber))
            .AsSplitQuery()
            .SingleOrDefaultAsync(s => s.Id == id, ct)
        ?? throw new NotFoundException();

    /// <summary>
    /// Starts a session from a template, or a freestyle one when templateId is null.
    /// If a session is already active it is returned instead, since only one may be active.
    /// </summary>
    public async Task<WorkoutSession> StartAsync(int? templateId, CancellationToken ct)
    {
        var active = await GetActiveAsync(ct);
        if (active is not null)
        {
            return active;
        }

        var userId = RequireUserId();
        var session = new WorkoutSession { UserId = userId, StartedAt = time.GetUtcNow() };

        if (templateId is { } id)
        {
            var template = await db.Templates
                .Include(t => t.Exercises).ThenInclude(e => e.Exercise)
                .SingleOrDefaultAsync(t => t.Id == id && !t.IsArchived, ct)
                ?? throw new NotFoundException("Template not found.");

            var (defaultIncrement, defaultSets, defaultRest) = await profiles.TrainingDefaultsAsync(ct);
            var settings = await SettingsAsync(template.Exercises.Select(e => e.ExerciseId), ct);
            var weight = template.Exercises.Any(e => e.Exercise.BodyweightShare != null) ? await WeighInAsync(session.StartedAt, ct) : null;
            var ordered = template.Exercises.OrderBy(e => e.SortOrder).ToList();
            var normalizedGroups = SupersetRules.Normalize(
                ordered.Select(e => new OrderedExercise(e.Id, e.SupersetGroup)).ToList(),
                (ordered.Max(e => e.SupersetGroup) ?? 0) + 1);
            session.TemplateId = template.Id;
            session.Exercises = ordered
                .Select((e, i) => Snapshot(new SessionExercise
                {
                    ExerciseId = e.ExerciseId,
                    SortOrder = i,
                    RepMin = e.RepMin,
                    RepMax = e.RepMax,
                    WorkingSets = e.WorkingSets ?? defaultSets,
                    WeightIncrementKg = settings.GetValueOrDefault(e.ExerciseId)?.WeightIncrementKg ?? defaultIncrement,
                    RestSeconds = e.RestSeconds ?? defaultRest,
                    SupersetGroup = normalizedGroups[i].SupersetGroup,
                }, e.Exercise, settings.GetValueOrDefault(e.ExerciseId), weight))
                .ToList();
        }

        db.Sessions.Add(session);
        try
        {
            await db.SaveAndShowWorkoutsAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation())
        {
            // Another request started a session at the same moment; use that one.
            db.ChangeTracker.Clear();
            return await GetActiveAsync(ct) ?? throw new InvalidOperationException("Active session vanished.", ex);
        }

        return session;
    }

    /// <summary>
    /// Records a set. Idempotent on ClientId: a retry of the same set returns the stored set
    /// instead of creating a second one.
    /// </summary>
    public async Task<SetEntry> LogSetAsync(LogSetInput input, CancellationToken ct)
    {
        var existing = await FindByClientIdAsync(input.ClientId, ct);
        if (existing is not null)
        {
            return existing;
        }

        var exercise = await db.SessionExercises.Include(e => e.Session).SingleOrDefaultAsync(e => e.Id == input.SessionExerciseId, ct)
            ?? throw new NotFoundException();
        Validate(input.WeightKg, input.Reps, input.Rpe, exercise.IsTimed);
        if (exercise.IsUnilateral && input.RepsRight is int right) Validate(input.WeightKg, right, input.Rpe, false);

        // Numbered in the order sets are logged, separately for warmups and working sets.
        var lastNumber = await db.Sets
            .Where(s => s.SessionExerciseId == exercise.Id && s.IsWarmup == input.IsWarmup)
            .MaxAsync(s => (int?)s.SetNumber, ct) ?? 0;

        var set = new SetEntry
        {
            ClientId = input.ClientId,
            SessionExerciseId = exercise.Id,
            SetNumber = lastNumber + 1,
            WeightKg = input.WeightKg,
            Reps = exercise.IsTimed ? 0 : input.Reps,
            RepsRight = exercise.IsUnilateral ? input.RepsRight ?? input.Reps : null,
            Seconds = exercise.IsTimed ? input.Reps : null,
            Rpe = input.Rpe,
            IsWarmup = input.IsWarmup,
            CompletedAt = CompletedAt(input.CompletedAt, exercise.Session.StartedAt),
        };
        db.Sets.Add(set);

        // A set beyond the rows the server knows of (sent by an older page from the offline queue) grows the count,
        // so the row it was logged in stays on screen.
        var logged = await db.Sets.CountAsync(s => s.SessionExerciseId == exercise.Id && s.IsWarmup == input.IsWarmup, ct) + 1;
        if (input.IsWarmup)
        {
            exercise.WarmupSlots = Math.Max(exercise.WarmupSlots, logged);
        }
        else
        {
            exercise.WorkingSets = Math.Max(exercise.WorkingSets, logged);
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation())
        {
            // A concurrent retry of the same set won the race.
            db.ChangeTracker.Clear();
            return await FindByClientIdAsync(input.ClientId, ct) ?? throw new NotFoundException();
        }

        return set;
    }

    /// <param name="amount">Seconds if the set was logged as a timed one, else repetitions.</param>
    public async Task<SetEntry> UpdateSetAsync(int setId, decimal weightKg, int amount, decimal? rpe, CancellationToken ct, int? repsRight = null, bool updateRpe = true)
    {
        var set = await db.Sets.Include(s => s.SessionExercise).SingleOrDefaultAsync(s => s.Id == setId, ct) ?? throw new NotFoundException();
        var timed = set.Seconds is not null;
        Validate(weightKg, amount, rpe, timed);
        set.WeightKg = weightKg;
        if (set.SessionExercise.IsUnilateral)
        {
            Validate(weightKg, repsRight ?? amount, rpe, false);
            set.RepsRight = repsRight ?? amount;
        }
        set.Reps = timed ? 0 : amount;
        set.Seconds = timed ? amount : null;
        if (updateRpe) set.Rpe = rpe;
        await db.SaveChangesAsync(ct);
        return set;
    }

    public async Task<SetEntry> DeleteSetAsync(int setId, CancellationToken ct)
    {
        var set = await db.Sets.Include(s => s.SessionExercise).SingleOrDefaultAsync(s => s.Id == setId, ct) ?? throw new NotFoundException();
        set.DeletedAt = time.GetUtcNow();
        await db.SaveChangesAsync(ct);
        return set;
    }

    public const int MaxWarmupSlots = 10;

    /// <summary>Adds an empty working-set or warm-up row to a session exercise. Stored, so a reload keeps it (SPEC 7).</summary>
    /// <param name="ramp">How many rows the whole warm-up ramp has: the first warm-up added brings them all.</param>
    /// <returns>The exercise and how many rows it got.</returns>
    public async Task<(SessionExercise Exercise, int Added)> AddSlotAsync(int sessionExerciseId, bool warmup, CancellationToken ct, int ramp = 0)
    {
        var exercise = await GetExerciseAsync(sessionExerciseId, ct);
        var logged = exercise.Sets.Count(s => s.IsWarmup == warmup);
        var current = Math.Max(warmup ? exercise.WarmupSlots : exercise.WorkingSets, logged);
        var max = warmup ? MaxWarmupSlots : ProfileLimits.MaxWorkingSets;
        if (current >= max)
        {
            throw new ValidationException(new Plate.Core.Text.LocalText("This exercise already has {0} rows of this kind.", max));
        }

        var added = 1;
        if (!warmup)
        {
            exercise.WorkingSets = current + 1;
        }
        else
        {
            if (current == 0 && ramp > 0) (added, exercise.WarmupRungsRemoved) = (ramp, 0);
            exercise.WarmupSlots = current + added;
        }

        await db.SaveChangesAsync(ct);
        return (exercise, added);
    }

    /// <summary>
    /// Removes one empty row. False when every row of that kind holds a logged set, or when it would leave no working set.
    /// </summary>
    /// <param name="rung">Which rung of the warm-up ramp the row was, if any.</param>
    public async Task<bool> RemoveSlotAsync(int sessionExerciseId, bool warmup, CancellationToken ct, int? rung = null)
    {
        var exercise = await GetExerciseAsync(sessionExerciseId, ct);
        var logged = exercise.Sets.Count(s => s.IsWarmup == warmup);
        if (warmup ? exercise.WarmupSlots <= logged : exercise.WorkingSets <= Math.Max(1, logged))
        {
            return false;
        }

        if (warmup)
        {
            exercise.WarmupSlots--;
            if (rung is >= 0 and < MaxWarmupSlots) exercise.WarmupRungsRemoved |= 1 << rung.Value;
        }
        else
        {
            exercise.WorkingSets--;
        }

        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>The weight of the last working set logged on this session exercise, or null.</summary>
    public Task<decimal?> LastWorkingWeightAsync(int sessionExerciseId, CancellationToken ct) =>
        db.Sets
            .Where(s => s.SessionExerciseId == sessionExerciseId && !s.IsWarmup)
            .OrderByDescending(s => s.SetNumber)
            .Select(s => (decimal?)s.WeightKg)
            .FirstOrDefaultAsync(ct);

    public async Task<SessionExercise> GetExerciseAsync(int sessionExerciseId, CancellationToken ct) =>
        await db.SessionExercises
            .Include(e => e.Exercise)
            .Include(e => e.Sets.OrderBy(x => x.IsWarmup ? 0 : 1).ThenBy(x => x.SetNumber))
            .SingleOrDefaultAsync(e => e.Id == sessionExerciseId, ct)
        ?? throw new NotFoundException();

    public async Task<int> AddExerciseAsync(int sessionId, int exerciseId, CancellationToken ct) =>
        (await AddExercisesAsync(sessionId, [exerciseId], ct)).FirstId!.Value;

    public async Task<(int? FirstId, Exercise? Duplicate)> AddExercisesAsync(int sessionId, IReadOnlyList<int> exerciseIds, CancellationToken ct)
    {
        var session = await db.Sessions.Include(s => s.Exercises).SingleOrDefaultAsync(s => s.Id == sessionId, ct)
            ?? throw new NotFoundException();
        if (exerciseIds.Count == 0)
        {
            return (null, null);
        }
        var live = await db.Exercises.Where(e => exerciseIds.Contains(e.Id) && !e.IsArchived)
            .ToDictionaryAsync(e => e.Id, ct);
        if (exerciseIds.Any(id => !live.ContainsKey(id)))
        {
            throw new NotFoundException("Exercise not found.");
        }

        var existing = session.Exercises.Select(e => e.ExerciseId).ToHashSet();
        var duplicate = exerciseIds.FirstOrDefault(existing.Contains);
        var next = session.Exercises.Count == 0 ? 0 : session.Exercises.Max(e => e.SortOrder) + 1;
        var (increment, workingSets, rest) = await profiles.TrainingDefaultsAsync(ct);
        var settings = await SettingsAsync(exerciseIds, ct);
        var weight = live.Values.Any(e => e.BodyweightShare != null) ? await WeighInAsync(session.StartedAt, ct) : null;
        SessionExercise? first = null;
        foreach (var id in exerciseIds)
        {
            var item = new SessionExercise
            {
                ExerciseId = id,
                SortOrder = next++,
                RepMin = TemplateExercise.DefaultRepMin,
                RepMax = TemplateExercise.DefaultRepMax,
                WorkingSets = workingSets,
                WeightIncrementKg = settings.GetValueOrDefault(id)?.WeightIncrementKg ?? increment,
                RestSeconds = rest,
            };
            Snapshot(item, live[id], settings.GetValueOrDefault(id), weight);
            session.Exercises.Add(item);
            first ??= item;
        }
        await db.SaveChangesAsync(ct);
        return (first!.Id, live.GetValueOrDefault(duplicate));
    }

    /// <summary>
    /// Swaps the exercise in a session slot for another one, for this session only (the template is not changed).
    /// With no sets logged on it, the slot itself takes the new exercise and keeps its planned sets, rep range and
    /// rest. With sets logged, they stay with the exercise they were done on: the slot keeps them and shrinks to them,
    /// and a new slot right after it holds the new exercise with the sets still planned (at least one) and the same rep
    /// range and rest. Either way the new exercise brings its own weight increase (its settings, else the profile's). A set from the offline queue that arrives later lands on the old
    /// slot, where it was logged. A set deleted recently enough to be undone is purged on an in-place swap, since undoing
    /// it would put it under the new exercise. Returns the session and the slot that now holds the new exercise.
    /// </summary>
    public async Task<(int SessionId, int SessionExerciseId)> SwapExerciseAsync(int sessionExerciseId, int exerciseId, CancellationToken ct)
    {
        var item = await db.SessionExercises.Include(e => e.Sets).SingleOrDefaultAsync(e => e.Id == sessionExerciseId, ct)
            ?? throw new NotFoundException();
        var exercise = await db.Exercises.SingleOrDefaultAsync(e => e.Id == exerciseId && !e.IsArchived, ct)
            ?? throw new NotFoundException("Exercise not found.");
        var settings = (await SettingsAsync([exercise.Id], ct)).GetValueOrDefault(exercise.Id);
        var weight = exercise.BodyweightShare != null ? await WeighInAsync(
            await db.Sessions.Where(s => s.Id == item.SessionId).Select(s => s.StartedAt).SingleAsync(ct), ct) : null;
        var increment = settings?.WeightIncrementKg
            ?? (await profiles.TrainingDefaultsAsync(ct)).WeightIncrementKg;

        if (item.Sets.Count == 0)
        {
            await db.Sets.IgnoreQueryFilters([AppDbContext.SoftDeleteFilter])
                .Where(s => s.SessionExerciseId == item.Id && s.DeletedAt != null)
                .ExecuteDeleteAsync(ct);
            item.ExerciseId = exercise.Id;
            item.WeightIncrementKg = increment;
            item.WarmupRungsRemoved = 0;
            Snapshot(item, exercise, settings, weight);
            await db.SaveChangesAsync(ct);
            return (item.SessionId, item.Id);
        }

        var working = item.Sets.Count(s => !s.IsWarmup);
        var siblings = await db.SessionExercises.Where(e => e.SessionId == item.SessionId).OrderBy(e => e.SortOrder).ThenBy(e => e.Id).ToListAsync(ct);
        var replacement = new SessionExercise
        {
            SessionId = item.SessionId,
            ExerciseId = exercise.Id,
            SortOrder = item.SortOrder + 1,
            RepMin = item.RepMin,
            RepMax = item.RepMax,
            WorkingSets = Math.Max(1, item.WorkingSets - working),
            WeightIncrementKg = increment,
            RestSeconds = item.RestSeconds,
        };
        Snapshot(replacement, exercise, settings, weight);
        item.WorkingSets = working;
        item.WarmupSlots = item.Sets.Count(s => s.IsWarmup);

        const int replacementSentinel = -1;
        var layout = SupersetRules.AfterSwapWithLoggedSets(TemplateService.ToOrdered(siblings), item.Id, replacementSentinel);
        var byId = siblings.ToDictionary(e => e.Id);
        byId[replacementSentinel] = replacement;
        for (var i = 0; i < layout.Count; i++)
        {
            var target = byId[layout[i].Id];
            target.SortOrder = i;
            target.SupersetGroup = layout[i].SupersetGroup;
        }
        db.SessionExercises.Add(replacement);
        await db.SaveChangesAsync(ct);
        return (item.SessionId, replacement.Id);
    }

    /// <summary>Puts the session's exercises in the given order (Reorder mode); the ids must be exactly its exercises.</summary>
    public async Task ReorderAsync(int sessionId, IReadOnlyList<int> orderedIds, CancellationToken ct)
    {
        _ = await db.Sessions.SingleOrDefaultAsync(s => s.Id == sessionId, ct) ?? throw new NotFoundException();
        var items = await db.SessionExercises.Where(e => e.SessionId == sessionId).ToListAsync(ct);
        TemplateService.ApplyOrder(items, orderedIds, e => e.Id, (e, i) => e.SortOrder = i);
        var nextGroup = await NextSupersetGroupAsync(sessionId, ct);
        var ordered = items.OrderBy(e => e.SortOrder).ThenBy(e => e.Id).ToList();
        TemplateService.ApplySupersetLayout(ordered, SupersetRules.Normalize(TemplateService.ToOrdered(ordered), nextGroup));
        await db.SaveChangesAsync(ct);
    }

    public async Task<int> MoveExerciseAsync(int sessionExerciseId, int direction, CancellationToken ct)
    {
        var item = await db.SessionExercises.SingleOrDefaultAsync(e => e.Id == sessionExerciseId, ct) ?? throw new NotFoundException();
        var siblings = await db.SessionExercises.Where(e => e.SessionId == item.SessionId).OrderBy(e => e.SortOrder).ThenBy(e => e.Id).ToListAsync(ct);
        var (movedLayout, moved) = SupersetRules.Move(TemplateService.ToOrdered(siblings), sessionExerciseId, direction);
        if (moved)
        {
            TemplateService.ApplySupersetLayout(siblings, movedLayout);
            await db.SaveChangesAsync(ct);
        }

        return item.SessionId;
    }

    /// <summary>Links this session exercise with the one right below it into one superset (SPEC section 7).</summary>
    public async Task<int> LinkWithNextAsync(int sessionExerciseId, CancellationToken ct)
    {
        var item = await db.SessionExercises.SingleOrDefaultAsync(e => e.Id == sessionExerciseId, ct) ?? throw new NotFoundException();
        var siblings = await db.SessionExercises.Where(e => e.SessionId == item.SessionId).OrderBy(e => e.SortOrder).ThenBy(e => e.Id).ToListAsync(ct);
        var nextGroup = await NextSupersetGroupAsync(item.SessionId, ct);
        TemplateService.ApplySupersetLayout(siblings, SupersetRules.LinkWithNext(TemplateService.ToOrdered(siblings), sessionExerciseId, nextGroup));
        await db.SaveChangesAsync(ct);
        return item.SessionId;
    }

    /// <summary>Removes this session exercise from its superset, dissolving a 2-exercise pair cleanly.</summary>
    public async Task<int> UnlinkAsync(int sessionExerciseId, CancellationToken ct)
    {
        var item = await db.SessionExercises.SingleOrDefaultAsync(e => e.Id == sessionExerciseId, ct) ?? throw new NotFoundException();
        var siblings = await db.SessionExercises.Where(e => e.SessionId == item.SessionId).OrderBy(e => e.SortOrder).ThenBy(e => e.Id).ToListAsync(ct);
        var nextGroup = await NextSupersetGroupAsync(item.SessionId, ct);
        TemplateService.ApplySupersetLayout(siblings, SupersetRules.Unlink(TemplateService.ToOrdered(siblings), sessionExerciseId, nextGroup));
        await db.SaveChangesAsync(ct);
        return item.SessionId;
    }

    private async Task<int> NextSupersetGroupAsync(int sessionId, CancellationToken ct) =>
        (await db.SessionExercises.IgnoreQueryFilters([AppDbContext.SoftDeleteFilter])
            .Where(e => e.SessionId == sessionId)
            .MaxAsync(e => e.SupersetGroup, ct) ?? 0) + 1;

    /// <summary>Removes an exercise from the session and hides its sets; undo can restore both.</summary>
    public async Task<int> RemoveExerciseAsync(int sessionExerciseId, CancellationToken ct)
    {
        var item = await db.SessionExercises.SingleOrDefaultAsync(e => e.Id == sessionExerciseId, ct) ?? throw new NotFoundException();
        item.DeletedAt = time.GetUtcNow();
        await db.SaveChangesAsync(ct);
        return item.SessionId;
    }

    public async Task SetNotesAsync(int sessionId, string? notes, CancellationToken ct)
    {
        var session = await db.Sessions.SingleOrDefaultAsync(s => s.Id == sessionId, ct) ?? throw new NotFoundException();
        var trimmed = notes?.Trim();
        if (trimmed?.Length > 2000)
        {
            throw new ValidationException(new Plate.Core.Text.LocalText("Notes can be at most {0} characters.", 2000));
        }

        session.Notes = string.IsNullOrEmpty(trimmed) ? null : trimmed;
        await db.SaveChangesAsync(ct);
    }

    public async Task<SessionSummary> FinishAsync(int sessionId, CancellationToken ct)
    {
        var session = await db.Sessions.SingleOrDefaultAsync(s => s.Id == sessionId, ct) ?? throw new NotFoundException();
        session.EndedAt ??= time.GetUtcNow();
        await db.SaveChangesAsync(ct);
        return await SummaryAsync(sessionId, ct);
    }

    public async Task<SessionSummary> SummaryAsync(int sessionId, CancellationToken ct)
    {
        var session = await GetAsync(sessionId, ct);
        var end = session.EndedAt ?? time.GetUtcNow();
        var workingSets = session.Exercises.Sum(e => e.Sets.Count(s => !s.IsWarmup));
        return new SessionSummary(session, end - session.StartedAt, workingSets);
    }

    /// <summary>Permanently deletes a session and everything logged in it.</summary>
    public async Task DeleteAsync(int sessionId, CancellationToken ct)
    {
        var session = await db.Sessions.SingleOrDefaultAsync(s => s.Id == sessionId, ct) ?? throw new NotFoundException();
        db.Sessions.Remove(session);
        await db.SaveChangesAsync(ct);
    }

    public const int HistoryPageSize = 30;

    /// <summary>A page of the workouts, newest first. The one in progress, if there is one, is among them.</summary>
    public Task<Paged<HistoryItem>> HistoryAsync(int page, CancellationToken ct) =>
        db.Sessions
            .OrderByDescending(s => s.StartedAt).ThenByDescending(s => s.Id)
            .Select(s => new HistoryItem(
                s.Id,
                s.Template != null ? s.Template.Name : "Freestyle",
                s.StartedAt,
                s.EndedAt,
                s.Exercises.SelectMany(e => e.Sets).Count(x => !x.IsWarmup)))
            .PageAsync(page, HistoryPageSize, ct);

    /// <summary>
    /// The last few finished sessions, newest started first: Today picks "Done today" and the next template from them
    /// in one query.
    /// </summary>
    public Task<List<HistoryItem>> RecentFinishedAsync(int take, CancellationToken ct) =>
        db.Sessions
            .Where(s => s.EndedAt != null)
            .OrderByDescending(s => s.StartedAt)
            .Take(take)
            .Select(s => new HistoryItem(
                s.Id,
                s.Template != null ? s.Template.Name : "Freestyle",
                s.StartedAt,
                s.EndedAt,
                s.Exercises.SelectMany(e => e.Sets).Count(x => !x.IsWarmup),
                s.TemplateId))
            .ToListAsync(ct);

    public Task<int?> LastCompletedTemplateIdAsync(CancellationToken ct) =>
        db.Sessions
            .Where(s => s.EndedAt != null && s.TemplateId != null)
            .OrderByDescending(s => s.StartedAt)
            .Select(s => s.TemplateId)
            .FirstOrDefaultAsync(ct);

    /// <summary>Finished template sessions within the recent weekday-detection window, newest started first.</summary>
    public async Task<List<(int TemplateId, DateTimeOffset StartedAt)>> RecentTemplateHistoryAsync(int windowDays, CancellationToken ct)
    {
        // +2 days covers any UTC/local time-zone offset before converting StartedAt to local DateOnly.
        var since = time.GetUtcNow().AddDays(-(windowDays + 2));
        var rows = await db.Sessions
            .Where(s => s.EndedAt != null && s.TemplateId != null && s.StartedAt >= since)
            .OrderByDescending(s => s.StartedAt)
            .Select(s => new { TemplateId = s.TemplateId!.Value, s.StartedAt })
            .ToListAsync(ct);
        return rows.Select(r => (r.TemplateId, r.StartedAt)).ToList();
    }

    private async Task<SetEntry?> FindByClientIdAsync(Guid clientId, CancellationToken ct)
    {
        // Look past the query filter so another user's ClientId is recognised, then refuse it explicitly.
        var set = await db.Sets.IgnoreQueryFilters()
            .Include(s => s.SessionExercise).ThenInclude(e => e.Session)
            .SingleOrDefaultAsync(s => s.ClientId == clientId, ct);

        if (set is null)
        {
            return null;
        }

        if (set.SessionExercise.Session.UserId != RequireUserId())
        {
            throw new NotFoundException();
        }

        return set;
    }

    /// <summary>
    /// The time the phone says the set was done, so a set sent late from the offline queue keeps its real time.
    /// A clock that is clearly wrong (before the session or in the future) falls back to now.
    /// </summary>
    private DateTimeOffset CompletedAt(DateTimeOffset? client, DateTimeOffset sessionStart)
    {
        var now = time.GetUtcNow();
        if (client is { } t && t >= sessionStart.AddMinutes(-1) && t <= now.AddMinutes(5))
        {
            return t.ToUniversalTime();
        }

        return now;
    }

    private static void Validate(decimal weightKg, int amount, decimal? rpe, bool timed)
    {
        if (SetRules.Validate(weightKg, amount, rpe, timed) is { } error)
        {
            throw new ValidationException(error);
        }
    }

    private async Task<Dictionary<int, UserExerciseSettings>> SettingsAsync(IEnumerable<int> exerciseIds, CancellationToken ct)
    {
        var ids = exerciseIds.Distinct().ToList();
        return await db.ExerciseSettings.AsNoTracking().Where(s => ids.Contains(s.ExerciseId)).ToDictionaryAsync(s => s.ExerciseId, ct);
    }

    private async Task<decimal?> WeighInAsync(DateTimeOffset start, CancellationToken ct)
    {
        var zone = await db.Profiles.Select(p => p.TimeZoneId).SingleOrDefaultAsync(ct) ?? UserProfile.DefaultTimeZoneId;
        var day = Plate.Core.Time.UserClock.Today(start, zone);
        return await db.Bodyweights.Where(b => b.Date <= day).OrderByDescending(b => b.Date)
            .Select(b => (decimal?)b.WeightKg).FirstOrDefaultAsync(ct);
    }

    /// <summary>
    /// Counts an exercise in the running workout as its settings now say, one side at a time or both and dumbbells per hand
    /// or together, so the choice made before its first set counts at once.
    /// </summary>
    /// <returns>
    /// Applied is false when it has sets logged the other way; those and the rest of its card stay as they are. Slot is its
    /// place in the running workout, null when it isn't in one.
    /// </returns>
    public async Task<(bool Applied, int? Slot)> ApplyCountingAsync(int exerciseId, CancellationToken ct)
    {
        var settings = (await SettingsAsync([exerciseId], ct)).GetValueOrDefault(exerciseId);
        var items = await db.SessionExercises.Include(e => e.Exercise).Include(e => e.Sets)
            .Where(e => e.ExerciseId == exerciseId && e.Session.EndedAt == null)
            .ToListAsync(ct);
        var changed = items.Where(e => e.IsUnilateral != Sides.OneAtATime(e.Exercise, settings) || e.DumbbellLoad != Sides.Load(e.Exercise, settings)).ToList();
        foreach (var item in changed.Where(e => e.Sets.Count == 0))
        {
            // As in a swap: an undo can't put a set counted the other way back under it.
            await db.Sets.IgnoreQueryFilters([AppDbContext.SoftDeleteFilter])
                .Where(s => s.SessionExerciseId == item.Id && s.DeletedAt != null)
                .ExecuteDeleteAsync(ct);
            item.IsUnilateral = Sides.OneAtATime(item.Exercise, settings);
            item.DumbbellLoad = Sides.Load(item.Exercise, settings);
        }

        await db.SaveChangesAsync(ct);
        return (changed.All(e => e.Sets.Count == 0), items.FirstOrDefault()?.Id);
    }

    private static SessionExercise Snapshot(SessionExercise item, Exercise exercise, UserExerciseSettings? settings, decimal? weight)
    {
        item.IsTimed = exercise.IsTimed;
        item.BodyweightShare = exercise.BodyweightShare;
        item.BodyweightKg = exercise.BodyweightShare == null ? null : weight;
        item.IsAssisted = exercise.IsAssisted;
        item.IsUnilateral = Sides.OneAtATime(exercise, settings);
        item.DumbbellLoad = Sides.Load(exercise, settings);
        return item;
    }

    private string RequireUserId() =>
        currentUser.UserId ?? throw new InvalidOperationException("No signed-in user.");
}
