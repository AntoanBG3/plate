using Plate.Core.Analytics;
using Plate.Core.Domain;
using Plate.Core.Training;
using Plate.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Features.Analytics;

public record PersonalRecord(string ExerciseName, decimal E1rmKg, decimal? PreviousBestKg, bool IsCustom = false);

public record E1rmPoint(DateOnly Date, decimal E1rmKg);

public record ExerciseOption(int Id, string Name, bool IsCustom = false, bool HasE1rm = false, bool IsTimed = false);

public record VolumeComparison(IsoWeek ThisWeek, IReadOnlyList<(Muscle Muscle, decimal ThisWeek, decimal LastWeek)> Muscles);

/// <summary>Reads training history for progression suggestions, records and charts. The math lives in Core.</summary>
public class TrainingAnalytics(AppDbContext db, TimeProvider time)
{
    public async Task<(Dictionary<int, ProgressionSuggestion?> Suggestions, Dictionary<int, IReadOnlyList<LoggedSet>> LastTime)>
        GuidanceAsync(WorkoutSession session, CancellationToken ct)
    {
        var histories = await RecentHistoryAsync(session.Exercises.Select(e => e.Id).ToArray(), session, ct);
        var suggestions = new Dictionary<int, ProgressionSuggestion?>();
        var lastTime = new Dictionary<int, IReadOnlyList<LoggedSet>>();
        foreach (var exercise in session.Exercises)
        {
            var history = histories.GetValueOrDefault(exercise.Id) ?? [];
            suggestions[exercise.Id] = Progression.Suggest(Rules(exercise), await SameKindAsync(exercise, history, session, ct));
            if (history.Count > 0)
            {
                lastTime[exercise.Id] = history[0].Where(s => !s.IsWarmup).ToList();
            }
        }
        return (suggestions, lastTime);
    }

    private static ProgressionRules Rules(SessionExercise exercise) =>
        new(exercise.RepMin, exercise.RepMax, exercise.WorkingSets, exercise.WeightIncrementKg,
            exercise.BodyweightShare != null || exercise.Exercise.Equipment == Equipment.Bodyweight, exercise.IsTimed, exercise.IsAssisted);

    /// <summary>
    /// The inputs the progression rules received for one session exercise, and what they suggested; a feedback
    /// report keeps them so the case can be replayed in a Core test (SPEC 11).
    /// </summary>
    public async Task<(SessionExercise Exercise, ProgressionRules Rules, List<IReadOnlyList<LoggedSet>> History, ProgressionSuggestion? Suggestion)> SuggestionInputsAsync(
        int sessionExerciseId, CancellationToken ct)
    {
        var exercise = await db.SessionExercises
            .Include(e => e.Session)
            .Include(e => e.Exercise)
            .FirstOrDefaultAsync(e => e.Id == sessionExerciseId, ct) ?? throw new NotFoundException("Exercise not found.");
        var histories = await RecentHistoryAsync([exercise.Id], exercise.Session, ct);
        var history = await SameKindAsync(exercise, histories.GetValueOrDefault(exercise.Id) ?? [], exercise.Session, ct);
        var rules = Rules(exercise);
        return (exercise, rules, history, Progression.Suggest(rules, history));
    }

    /// <summary>
    /// The session's best e1RM per exercise that beats every earlier session's. One side at a time and both are compared
    /// apart: an arm alone lifts less. So are workouts from before the first weigh-in, which leave the bodyweight out.
    /// </summary>
    public async Task<List<PersonalRecord>> RecordsAsync(WorkoutSession session, CancellationToken ct)
    {
        var exerciseIds = session.Exercises.Select(e => e.ExerciseId).Distinct().ToList();
        var earlier = await db.Sets
            .Where(s => !s.IsWarmup
                && exerciseIds.Contains(s.SessionExercise.ExerciseId)
                && s.SessionExercise.SessionId != session.Id
                && s.SessionExercise.Session.StartedAt < session.StartedAt)
            .Select(s => new { s.SessionExercise.ExerciseId, Set = new LoggedSet(s.WeightKg, s.Reps, s.IsWarmup, s.Seconds, s.Rpe, s.RepsRight,
                    new LoadRules(s.SessionExercise.BodyweightShare, s.SessionExercise.BodyweightKg, s.SessionExercise.IsAssisted,
                        s.SessionExercise.DumbbellLoad, s.SessionExercise.IsUnilateral)) })
            .ToListAsync(ct);

        var records = new List<PersonalRecord>();
        foreach (var group in session.Exercises.GroupBy(e => (e.ExerciseId, e.IsUnilateral)))
        {
            var load = group.First();
            var best = OneRepMax.Best(group.SelectMany(e => e.Sets).Select(s => ToLogged(s).CountedAs(load.DumbbellLoad)));
            if (best is null)
            {
                continue;
            }

            var previous = OneRepMax.Best(earlier
                .Where(s => (s.ExerciseId, s.Set.Load.IsUnilateral) == group.Key && s.Set.Load.BodyweightKg is null == load.BodyweightKg is null)
                .Select(s => s.Set.CountedAs(load.DumbbellLoad)));

            // The first time an exercise is done is not a record, just a baseline.
            if (previous is not null && Round(best.Value) > Round(previous.Value))
            {
                records.Add(new PersonalRecord(group.First().Exercise.Name, Round(best.Value), Round(previous.Value), group.First().Exercise.OwnerUserId is not null));
            }
        }

        return records;
    }

    /// <summary>
    /// Exercises done for the first time in this session, with their best e1RM: a baseline, shown apart from records.
    /// </summary>
    public async Task<List<PersonalRecord>> FirstTimesAsync(WorkoutSession session, CancellationToken ct)
    {
        var exerciseIds = session.Exercises.Select(e => e.ExerciseId).Distinct().ToList();
        var done = (await EstimableSets()
            .Where(s => exerciseIds.Contains(s.SessionExercise.ExerciseId)
                && s.SessionExercise.SessionId != session.Id
                && s.SessionExercise.Session.StartedAt < session.StartedAt)
            .Select(s => s.SessionExercise.ExerciseId)
            .Distinct()
            .ToListAsync(ct)).ToHashSet();

        return session.Exercises
            .GroupBy(e => e.ExerciseId)
            .Where(g => !done.Contains(g.Key))
            .Select(g => (Exercise: g.First().Exercise, Best: OneRepMax.Best(g.SelectMany(e => e.Sets).Select(ToLogged))))
            .Where(x => x.Best is not null)
            .Select(x => new PersonalRecord(x.Exercise.Name, Round(x.Best!.Value), null, x.Exercise.OwnerUserId is not null))
            .ToList();
    }

    private IQueryable<SetEntry> EstimableSets() => db.Sets.Where(s => !s.IsWarmup &&
        Math.Min(s.Reps, s.RepsRight ?? s.Reps) >= 1 && Math.Min(s.Reps, s.RepsRight ?? s.Reps) <= OneRepMax.MaxReps &&
        (s.SessionExercise.BodyweightKg == null ? s.WeightKg > 0 :
            s.SessionExercise.IsAssisted ? s.SessionExercise.BodyweightKg * s.SessionExercise.BodyweightShare > s.WeightKg :
            s.WeightKg + s.SessionExercise.BodyweightKg * s.SessionExercise.BodyweightShare > 0));

    public async Task<List<ExerciseOption>> ExercisesWithHistoryAsync(CancellationToken ct)
    {
        var estimable = EstimableSets();
        return await db.Exercises
            .Where(e => db.Sets.Any(s => !s.IsWarmup && s.SessionExercise.ExerciseId == e.Id))
            .Select(e => new ExerciseOption(e.Id, e.Name, e.OwnerUserId != null,
                estimable.Any(s => s.SessionExercise.ExerciseId == e.Id),
                e.IsTimed))
            .ToListAsync(ct);
    }

    /// <summary>Best e1RM per session for one exercise, oldest first, done the way it was last, one side at a time or both, and in that workout's dumbbell weight.</summary>
    public async Task<List<E1rmPoint>> E1rmSeriesAsync(int exerciseId, CancellationToken ct)
    {
        var zone = await ZoneAsync(ct);
        var rows = await db.Sets
            .Where(s => !s.IsWarmup && s.SessionExercise.ExerciseId == exerciseId)
            .Select(s => new { s.SessionExercise.SessionId, s.SessionExercise.Session.StartedAt, Set = new LoggedSet(s.WeightKg, s.Reps, s.IsWarmup, s.Seconds, s.Rpe, s.RepsRight,
                    new LoadRules(s.SessionExercise.BodyweightShare, s.SessionExercise.BodyweightKg, s.SessionExercise.IsAssisted,
                        s.SessionExercise.DumbbellLoad, s.SessionExercise.IsUnilateral)) })
            .ToListAsync(ct);

        var last = rows.MaxBy(r => r.StartedAt)?.Set.Load ?? default;
        return rows
            .Where(r => r.Set.Load.IsUnilateral == last.IsUnilateral)
            .GroupBy(r => new { r.SessionId, r.StartedAt })
            .Select(g => new
            {
                g.Key.StartedAt,
                Best = OneRepMax.Best(g.Select(r => r.Set.CountedAs(last.DumbbellLoad))),
            })
            .Where(x => x.Best is not null)
            .OrderBy(x => x.StartedAt)
            .Select(x => new E1rmPoint(Plate.Core.Time.UserClock.Today(x.StartedAt, zone), Round(x.Best!.Value)))
            .ToList();
    }

    /// <summary>What the account did with one exercise in its finished workouts (SPEC 5.2).</summary>
    /// <param name="oneSided">One side at a time or both; null for the way it was done last.</param>
    /// <param name="load">How dumbbells count in the best and the heaviest; null as they did last.</param>
    /// <returns>And whether there are workouts done the other way, which aren't in it.</returns>
    public async Task<(ExerciseHistory History, bool OtherWay)> HistoryAsync(Exercise exercise, bool? oneSided, DumbbellLoad? load, CancellationToken ct)
    {
        var zone = await ZoneAsync(ct);
        var rows = await db.Sets
            .Where(s => !s.IsWarmup && s.SessionExercise.ExerciseId == exercise.Id && s.SessionExercise.Session.EndedAt != null)
            .OrderBy(s => s.CompletedAt).ThenBy(s => s.SetNumber).ThenBy(s => s.Id)
            .Select(s => new { s.SessionExercise.SessionId, s.SessionExercise.Session.StartedAt, Set = new LoggedSet(s.WeightKg, s.Reps, s.IsWarmup, s.Seconds, s.Rpe, s.RepsRight,
                    new LoadRules(s.SessionExercise.BodyweightShare, s.SessionExercise.BodyweightKg, s.SessionExercise.IsAssisted,
                        s.SessionExercise.DumbbellLoad, s.SessionExercise.IsUnilateral)) })
            .ToListAsync(ct);
        oneSided ??= rows.MaxBy(r => r.StartedAt)?.Set.Load.IsUnilateral;
        var sameWay = rows.Where(r => r.Set.Load.IsUnilateral == oneSided).ToList();
        var sessions = sameWay
            .GroupBy(r => (r.SessionId, r.StartedAt))
            .OrderByDescending(g => g.Key.StartedAt).ThenByDescending(g => g.Key.SessionId)
            .Select(g => new DoneSets(Plate.Core.Time.UserClock.Today(g.Key.StartedAt, zone), g.Select(r => r.Set).ToList()))
            .ToList();
        return (ExerciseHistory.Of(sessions, exercise.IsTimed, exercise.IsAssisted, Plate.Core.Time.UserClock.Today(time.GetUtcNow(), zone), load), sameWay.Count < rows.Count);
    }

    /// <summary>Working sets per muscle for this ISO week and the one before, in the user's time zone.</summary>
    public async Task<VolumeComparison> VolumeAsync(CancellationToken ct)
    {
        var zone = await ZoneAsync(ct);
        var thisWeek = IsoWeek.Of(Plate.Core.Time.UserClock.Today(time.GetUtcNow(), zone));
        var lastWeek = thisWeek.Previous();
        var since = new DateTimeOffset(lastWeek.Monday.AddDays(-1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

        var rows = await db.Sets
            .Where(s => !s.IsWarmup && s.SessionExercise.Session.StartedAt >= since)
            .Select(s => new { s.SessionExercise.Session.StartedAt, s.SessionExercise.Exercise.PrimaryMuscle, s.SessionExercise.Exercise.SecondaryMuscles })
            .ToListAsync(ct);

        var weeks = WeeklyVolume.Calculate(rows.Select(r => new VolumeSet(Plate.Core.Time.UserClock.Today(r.StartedAt, zone), r.PrimaryMuscle, r.SecondaryMuscles)));
        var current = weeks.GetValueOrDefault(thisWeek) ?? [];
        var previous = weeks.GetValueOrDefault(lastWeek) ?? [];

        var muscles = Enum.GetValues<Muscle>()
            .Select(m => (m, current.GetValueOrDefault(m), previous.GetValueOrDefault(m)))
            .ToList();
        return new VolumeComparison(thisWeek, muscles);
    }

    /// <summary>
    /// An own exercise can switch between repetitions and time. Its last sessions then hold sets of the other kind, which
    /// suggest nothing, so the last ones of its own kind are read instead.
    /// </summary>
    private async Task<List<IReadOnlyList<LoggedSet>>> SameKindAsync(
        SessionExercise exercise, List<IReadOnlyList<LoggedSet>> history, WorkoutSession current, CancellationToken ct) =>
        history.Any(session => session.Any(s => !s.IsWarmup && s.Seconds is not null != exercise.IsTimed))
            ? (await RecentHistoryAsync([exercise.Id], current, ct, exercise.IsTimed)).GetValueOrDefault(exercise.Id) ?? []
            : history;

    /// <param name="timed">Only sessions with a working set of this kind; null for the last ones of either.</param>
    private async Task<Dictionary<int, List<IReadOnlyList<LoggedSet>>>> RecentHistoryAsync(int[] slotIds, WorkoutSession current, CancellationToken ct, bool? timed = null)
    {
        var rows = await (
            // Do not carry a combined weight into a per-hand slot, or added weight into assistance.
            from exercise in db.SessionExercises.Where(e => e.SessionId == current.Id && slotIds.Contains(e.Id))
            from previous in db.Sessions.Where(s => s.StartedAt < current.StartedAt &&
                s.Exercises.Any(e => e.ExerciseId == exercise.ExerciseId && e.DumbbellLoad == exercise.DumbbellLoad &&
                    e.BodyweightShare == exercise.BodyweightShare && e.IsAssisted == exercise.IsAssisted && e.IsUnilateral == exercise.IsUnilateral &&
                    e.Sets.Any(set => !set.IsWarmup && (timed == null || set.Seconds != null == timed))))
                .OrderByDescending(s => s.StartedAt).ThenByDescending(s => s.Id).Take(2)
            from set in db.Sets.Where(s => s.SessionExercise.SessionId == previous.Id && s.SessionExercise.ExerciseId == exercise.ExerciseId &&
                s.SessionExercise.DumbbellLoad == exercise.DumbbellLoad && s.SessionExercise.IsAssisted == exercise.IsAssisted &&
                s.SessionExercise.BodyweightShare == exercise.BodyweightShare && s.SessionExercise.IsUnilateral == exercise.IsUnilateral)
            orderby previous.StartedAt descending, previous.Id descending, set.CompletedAt, set.SetNumber, set.Id
            select new { SlotId = exercise.Id, SessionId = previous.Id, set.WeightKg, set.Reps, set.IsWarmup, set.Seconds, set.Rpe, set.RepsRight }
        ).ToListAsync(ct);

        return rows.GroupBy(r => r.SlotId).ToDictionary(g => g.Key, g => g.GroupBy(r => r.SessionId)
            .Select(session => (IReadOnlyList<LoggedSet>)session.Select(r => new LoggedSet(r.WeightKg, r.Reps, r.IsWarmup, r.Seconds, r.Rpe, r.RepsRight)).ToList())
            .ToList());
    }

    private async Task<string> ZoneAsync(CancellationToken ct) =>
        await db.Profiles.Select(p => p.TimeZoneId).SingleOrDefaultAsync(ct) ?? UserProfile.DefaultTimeZoneId;

    private static LoggedSet ToLogged(SetEntry s) => new LoggedSet(s.WeightKg, s.Reps, s.IsWarmup, s.Seconds, s.Rpe, s.RepsRight,
                    new LoadRules(s.SessionExercise.BodyweightShare, s.SessionExercise.BodyweightKg, s.SessionExercise.IsAssisted,
                        s.SessionExercise.DumbbellLoad, s.SessionExercise.IsUnilateral));

    private static decimal Round(decimal value) => Math.Round(value, 1);
}
