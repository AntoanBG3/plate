using Plate.Core.Analytics;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Core.Summary;
using Plate.Core.Time;
using Plate.Web.Data;
using Plate.Web.Features.Analytics;
using Plate.Web.Features.Body;
using Plate.Web.Features.Food;
using Plate.Web.Features.Profile;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Features.Summary;

/// <summary>What Today shows for the weekly summary: the stored one, or whether one can be written now.</summary>
public record WeeklySummaryState(WeeklySummary? Stored, bool CanWrite);

/// <summary>
/// Last week's AI summary (SPEC 6.5): gathers the week's numbers, has the model write it once, and stores it for the
/// rest of the week. Today reads the stored one; writing happens from a separate request so the page never waits.
/// </summary>
public class WeeklySummaryService(
    AppDbContext db,
    ICurrentUser currentUser,
    ProfileService profiles,
    FoodLogService food,
    NutritionTargets targets,
    BodyweightService bodyweights,
    TrainingAnalytics analytics,
    IWeeklySummaryWriter writer,
    TimeProvider time,
    ILogger<WeeklySummaryService> log)
{
    public const int TopMuscles = 3;

    public async Task<WeeklySummaryState> StateAsync(CancellationToken ct)
    {
        var profile = await profiles.GetAsync(ct);
        if (!profile.WeeklySummaryEnabled)
        {
            return new WeeklySummaryState(null, false);
        }

        var monday = await LastMondayAsync(ct);
        var stored = await db.WeeklySummaries.AsNoTracking().SingleOrDefaultAsync(s => s.WeekStart == monday, ct);
        if (stored is not null && stored.Language == profile.Language)
        {
            return new WeeklySummaryState(stored, false);
        }

        var canWrite = await writer.IsAvailableAsync(ct) && await HasEnoughDataAsync(monday, profile, ct);
        return new WeeklySummaryState(null, canWrite);
    }

    /// <summary>Writes and stores last week's summary if there is none in the account's language; null when it can't.</summary>
    public async Task<WeeklySummary?> WriteAsync(CancellationToken ct)
    {
        var profile = await profiles.GetAsync(ct);
        if (!profile.WeeklySummaryEnabled) return null;
        var monday = await LastMondayAsync(ct);
        var existing = await db.WeeklySummaries.AsNoTracking().SingleOrDefaultAsync(s => s.WeekStart == monday, ct);
        if (existing?.Language == profile.Language) return existing;
        if (!await writer.IsAvailableAsync(ct)) return null;

        var facts = await FactsAsync(monday, ct);
        if (!facts.HasEnough) return null;
        var result = await writer.WriteAsync(facts, profile.Language == Language.Bulgarian, ct);
        if (result.Text is not { } text)
        {
            log.LogWarning("Weekly summary not written: {Error}", result.Error?.Format);
            return null;
        }

        var row = await db.WeeklySummaries.SingleOrDefaultAsync(s => s.WeekStart == monday, ct);
        if (row is null)
        {
            row = new WeeklySummary { UserId = currentUser.UserId ?? throw new InvalidOperationException("No signed-in user."), WeekStart = monday };
            db.WeeklySummaries.Add(row);
        }

        (row.Summary, row.Tips, row.Motivation) = (text.Summary, [.. text.Tips], text.Motivation);
        (row.Language, row.Model, row.CreatedAt) = (profile.Language, result.Model, time.GetUtcNow());
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Two visits raced and the other one stored this week's summary first.
            db.Entry(row).State = EntityState.Detached;
            return await db.WeeklySummaries.AsNoTracking().SingleAsync(s => s.WeekStart == monday, ct);
        }

        return row;
    }

    /// <summary>The numbers sent to the model for the week starting <paramref name="monday"/>.</summary>
    public async Task<WeekFacts> FactsAsync(DateOnly monday, CancellationToken ct)
    {
        var profile = await profiles.GetAsync(ct);
        var until = monday.AddDays(7);
        // The week is judged against the targets in force on its last day, not today's (SPEC 4, NutritionTargetDay).
        var lastDay = monday.AddDays(6);
        var macros = lastDay < await profiles.TodayAsync(ct)
            ? (await targets.ForDateAsync(lastDay, ct)).Targets?.Macros
            : (await targets.ForTodayAsync(ct)).Macros;
        var intake = await food.DaysBetweenAsync(monday, until, ct);
        var foodWeek = macros is null ? null : WeeklyNutrition.Between(intake, macros, monday, until);

        var weighIns = await bodyweights.WeighInsAsync(ct);
        var inWeek = weighIns.Count(w => w.Date >= monday && w.Date < until);
        var trendEnd = TrendWeight.On(weighIns, monday.AddDays(6));
        var trendStart = TrendWeight.On(weighIns, monday.AddDays(-1)) ?? TrendWeight.On(weighIns, monday);
        (decimal, decimal)? trend = trendStart is { } s && trendEnd is { } e ? (decimal.Round(s, 1), decimal.Round(e, 1)) : null;

        var sessions = await SessionsInWeek(monday, profile.TimeZoneId).AsNoTracking()
            .Include(x => x.Exercises).ThenInclude(x => x.Sets)
            .Include(x => x.Exercises).ThenInclude(x => x.Exercise)
            .AsSplitQuery()
            .ToListAsync(ct);

        var records = new List<string>();
        foreach (var session in sessions)
        {
            records.AddRange((await analytics.RecordsAsync(session, ct)).Select(r => $"{r.ExerciseName}: {r.E1rmKg:0.#} kg (was {r.PreviousBestKg:0.#})"));
        }

        var working = sessions.SelectMany(x => x.Exercises).SelectMany(x => x.Sets.Where(set => !set.IsWarmup).Select(_ => x.Exercise)).ToList();
        var muscles = WeeklyVolume.Calculate(working.Select(x => new VolumeSet(monday, x.PrimaryMuscle, x.SecondaryMuscles)))
            .Values.SelectMany(v => v)
            .OrderByDescending(m => m.Value)
            .Take(TopMuscles)
            .Select(m => m.Key.ToString())
            .ToList();

        return new WeekFacts(
            monday,
            profile.Goal,
            profile.TargetRatePercentPerWeek,
            CutCheck.BreakOverlaps(profile, monday, until.AddDays(-1)),
            foodWeek,
            macros,
            trend,
            inWeek,
            sessions.Count,
            working.Count,
            records,
            muscles,
            intake.Count(d => d.Totals.Kcal >= AdaptiveMaintenance.MinLoggedKcal));
    }

    private async Task<bool> HasEnoughDataAsync(DateOnly monday, UserProfile profile, CancellationToken ct)
    {
        var until = monday.AddDays(7);
        return await SessionsInWeek(monday, profile.TimeZoneId).AnyAsync(ct)
            || await db.Bodyweights.CountAsync(w => w.Date >= monday && w.Date < until, ct) >= WeekFacts.MinWeighIns
            || await db.FoodLog.Where(e => e.Date >= monday && e.Date < until).GroupBy(e => e.Date)
                .CountAsync(day => day.Sum(e => e.Kcal) >= AdaptiveMaintenance.MinLoggedKcal, ct) >= WeeklyNutrition.MinLoggedDays;
    }

    private IQueryable<WorkoutSession> SessionsInWeek(DateOnly monday, string zoneId)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);
        var from = TimeZoneInfo.ConvertTimeToUtc(monday.ToDateTime(TimeOnly.MinValue), zone);
        var until = TimeZoneInfo.ConvertTimeToUtc(monday.AddDays(7).ToDateTime(TimeOnly.MinValue), zone);
        return db.Sessions.Where(x => x.EndedAt != null && x.StartedAt >= from && x.StartedAt < until);
    }

    private async Task<DateOnly> LastMondayAsync(CancellationToken ct) => IsoWeek.Of(await profiles.TodayAsync(ct)).Previous().Monday;
}
