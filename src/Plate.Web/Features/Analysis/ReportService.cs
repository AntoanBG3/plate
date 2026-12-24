using System.Globalization;
using System.Linq.Expressions;
using Plate.Core.Analysis;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Core.Text;
using Plate.Core.Training;
using Plate.Web.Data;
using Plate.Web.Features.Body;
using Plate.Web.Features.Food;
using Plate.Web.Features.Profile;
using Plate.Web.Features.Training;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Features.Analysis;

/// <summary>What the report is asked for (SPEC 14.10), as it is in the address.</summary>
/// <param name="From">The first day; four weeks before the last one when left out.</param>
/// <param name="To">The last day; today when left out or in the future.</param>
/// <param name="By">What the charts and the table put the days together by.</param>
/// <param name="Kind">Only the exercises of this kind; all when left out. Like <paramref name="Muscle"/>, it is only about the training.</param>
/// <param name="Muscle">Only the exercises with this main muscle.</param>
public record ReportQuery(DateOnly? From = null, DateOnly? To = null, PeriodGrouping By = PeriodGrouping.Day, ExerciseCategory? Kind = null, Muscle? Muscle = null)
{
    public bool Filtered => Kind is not null || Muscle is not null;

    /// <summary>Cardio and stretching have no weight, so their amount is the time.</summary>
    public bool Timed => Kind?.IsTimed() ?? false;

    /// <summary>The query part of the address of the same report, with other dates when they are given.</summary>
    public string ToQueryString(DateOnly from, DateOnly to)
    {
        var inv = CultureInfo.InvariantCulture;
        return $"from={from.ToString("yyyy-MM-dd", inv)}&to={to.ToString("yyyy-MM-dd", inv)}&by={By}"
            + (Kind is { } kind ? $"&kind={kind}" : "") + (Muscle is { } muscle ? $"&muscle={muscle}" : "");
    }
}

/// <summary>What was trained in a period.</summary>
/// <param name="Duration">
/// From start to end, where a workout left open counts as at most <see cref="EnergyBurned.LongestWorkout"/>, as in the
/// calories. Of the timed exercises only, their logged time. Null for a part of the strength training, whose time isn't logged.
/// </param>
/// <param name="TonnageKg">Weight × repetitions of the working sets.</param>
/// <param name="BurnedKcal">Null when no weight was ever measured.</param>
public record TrainingTotals(int Workouts, TimeSpan? Duration, int WorkingSets, decimal TonnageKg, int? BurnedKcal);

/// <summary>The figures over the period's values (SPEC 14.7); null for what wasn't recorded in it.</summary>
/// <param name="BalanceKcal">The mean of the days that also have a daily need.</param>
/// <param name="Deviation">From the target in force on each day.</param>
/// <param name="Shares">Of all calories in the period.</param>
public record PeriodStatistics(
    SampleSummary? WeightKg,
    SampleSummary? Kcal,
    SampleSummary? ProteinG,
    SampleSummary? CarbsG,
    SampleSummary? FatG,
    decimal? BalanceKcal,
    TargetDeviation? Deviation,
    MacroShares? Shares);

/// <summary>The food of a week or a month: a day's average over its <paramref name="Days"/> with enough logged.</summary>
/// <param name="Start">Its first day, which can be before the period; only the days of the period count.</param>
public record FoodGroup(DateOnly Start, int Days, decimal Kcal, decimal ProteinG, decimal CarbsG, decimal FatG);

/// <summary>The training of a week or a month, by its first day.</summary>
/// <param name="Seconds">The logged time of cardio and stretching.</param>
public record TrainingGroup(DateOnly Start, int Workouts, decimal TonnageKg, int Seconds);

/// <summary>The report for a period (SPEC 14.10), both ends included.</summary>
/// <param name="Error">Why the period asked for can't be shown; then the default one is.</param>
/// <param name="Average">The 7-day average on each day with a weigh-in, counted also from the days before the period.</param>
/// <param name="Line">The regression line through the period's weigh-ins; null with fewer than <see cref="ReportService.MinForLine"/>.</param>
/// <param name="Days">Every day of the period with its food; null values where nothing was logged.</param>
/// <param name="Logged">The days the food statistics are over: with enough logged, and not today, which isn't over yet.</param>
/// <param name="FoodGroups">The weeks or months with a day in <paramref name="Logged"/>; empty when the report is by day.</param>
/// <param name="TrainingGroups">Every week or month of the period, also those without a workout. By week when the report is by day, since most days have no workout.</param>
public record PeriodReport(
    ReportQuery Query,
    DateOnly From,
    DateOnly To,
    DateOnly Today,
    LocalText? Error,
    IReadOnlyList<DayValue> WeighIns,
    IReadOnlyList<DayValue> Average,
    TrendLine? Line,
    IReadOnlyList<CalorieDay> Days,
    IReadOnlyList<CalorieDay> Logged,
    PeriodStatistics Statistics,
    IReadOnlyList<FoodGroup> FoodGroups,
    TrainingTotals Training,
    IReadOnlyList<TrainingGroup> TrainingGroups)
{
    /// <summary>The training time as it is shown: that of the sets is in seconds, so it is rounded like the chart of it.</summary>
    public TimeSpan? ShownDuration => Query.Timed && Training.Duration is { } time
        ? TimeSpan.FromMinutes((double)ReportCharts.Whole((decimal)time.TotalMinutes)) : Training.Duration;

    /// <summary>Eaten minus the daily need in force that day; null when either isn't known.</summary>
    public static decimal? Balance(CalorieDay day) => day is { Kcal: { } kcal, MaintenanceKcal: { } need } ? kcal - need : null;

    /// <summary>Eaten minus the target in force that day; null when either isn't known.</summary>
    public static decimal? OffTarget(CalorieDay day) => day is { Kcal: { } kcal, TargetKcal: { } target } ? kcal - target : null;
}

/// <summary>Reads a period's weigh-ins, food and workouts for the report; the statistics are in Plate.Core/Analysis.</summary>
public class ReportService(AppDbContext db, ProfileService profiles, BodyweightService bodyweights, BodyAnalytics body, WorkoutEnergy energy)
{
    /// <summary>The default period is this many days before today and today, the same as the forecast's.</summary>
    public const int DefaultDays = GoalForecast.WindowDays;
    public const int MaxDays = 366;
    public const int MinForLine = 3;

    /// <summary>The report that is asked for; without dates, the last four weeks and today.</summary>
    public async Task<PeriodReport> GetAsync(ReportQuery query, CancellationToken ct)
    {
        var profile = await profiles.GetAsync(ct);
        var today = await profiles.TodayAsync(ct);
        var (first, last, error) = Period(query.From, query.To, today);

        // The average needs the days before the period too, so it is calculated over everything and then cut.
        var allWeighIns = (await bodyweights.WeighInsAsync(ct)).Select(w => new DayValue(w.Date, w.WeightKg)).ToList();
        bool InPeriod(DayValue v) => v.Date >= first && v.Date <= last;
        var weighIns = allWeighIns.Where(InPeriod).ToList();
        var days = await body.DaysAsync(first, last, ct);
        var logged = days.Where(d => d.Kcal >= AdaptiveMaintenance.MinLoggedKcal && d.Date < today).ToList();
        var workouts = await WorkoutsAsync(query, first, last, profile.TimeZoneId, ct);

        return new PeriodReport(
            query,
            first,
            last,
            today,
            error,
            weighIns,
            Statistics.MovingAverage(allWeighIns).Where(InPeriod).ToList(),
            weighIns.Count >= MinForLine ? LinearRegression.Fit(weighIns) : null,
            days,
            logged,
            Describe(weighIns, logged),
            query.By == PeriodGrouping.Day ? [] : await FoodGroupsAsync(query.By, first, last < today ? last : today.AddDays(-1), ct),
            await TotalsAsync(query, workouts, ct),
            await TrainingGroupsAsync(query, first, last, profile.TimeZoneId, ct));
    }

    /// <summary>The period asked for, or the default one with the reason it can't be shown.</summary>
    internal static (DateOnly From, DateOnly To, LocalText? Error) Period(DateOnly? from, DateOnly? to, DateOnly today)
    {
        var last = to is { } end && end < today ? end : today;
        // An end in the year 1 has no days before it to go back to; it is refused below like any other that is too early.
        var first = from ?? (last < FoodDays.Earliest ? last : last.AddDays(-DefaultDays));
        LocalText? error = first < FoodDays.Earliest || last < FoodDays.Earliest ? new LocalText("That day is too far back.")
            : first > today ? new LocalText("The start can't be a day in the future.")
            : first > last ? new LocalText("The start has to be before the end.")
            : last.DayNumber - first.DayNumber >= MaxDays ? new LocalText("Choose a period of a year or less.")
            : null;
        return error is null ? (first, last, null) : (today.AddDays(-DefaultDays), today, error);
    }

    private static PeriodStatistics Describe(IReadOnlyList<DayValue> weighIns, IReadOnlyList<CalorieDay> logged)
    {
        var balances = logged.Select(PeriodReport.Balance).OfType<decimal>().ToList();
        return new PeriodStatistics(
            Statistics.Describe(weighIns.Select(w => w.Value)),
            Statistics.Describe(logged.Select(d => d.Kcal!.Value)),
            Statistics.Describe(logged.Select(d => d.ProteinG!.Value)),
            Statistics.Describe(logged.Select(d => d.CarbsG!.Value)),
            Statistics.Describe(logged.Select(d => d.FatG!.Value)),
            balances.Count > 0 ? balances.Average() : null,
            TargetDeviation.Of(logged.Where(d => d.TargetKcal is > 0).Select(d => new EatenAndTarget(d.Kcal!.Value, d.TargetKcal!.Value)).ToList()),
            MacroShares.Of(logged.Sum(d => d.ProteinG!.Value), logged.Sum(d => d.CarbsG!.Value), logged.Sum(d => d.FatG!.Value)));
    }

    /// <summary>A day of the food log, for the queries that group the days again.</summary>
    private sealed class FoodDay
    {
        public DateOnly Date { get; init; }
        public decimal Kcal { get; init; }
        public decimal ProteinG { get; init; }
        public decimal CarbsG { get; init; }
        public decimal FatG { get; init; }
    }

    /// <summary>
    /// The averages by week or month, calculated by the database: the log is grouped by day, the days with too little
    /// logged are left out (HAVING), and the rest are grouped by week or month. The rules are the same as for the days of
    /// the report.
    /// </summary>
    private async Task<List<FoodGroup>> FoodGroupsAsync(PeriodGrouping by, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var days = db.FoodLog
            .Where(e => e.Date >= from && e.Date <= to)
            .GroupBy(e => e.Date)
            .Where(g => Math.Round(g.Sum(e => e.Kcal)) >= AdaptiveMaintenance.MinLoggedKcal)
            .Select(g => new FoodDay
            {
                Date = g.Key,
                Kcal = Math.Round(g.Sum(e => e.Kcal)),
                ProteinG = Math.Round(g.Sum(e => e.ProteinG)),
                CarbsG = Math.Round(g.Sum(e => e.CarbsG)),
                FatG = Math.Round(g.Sum(e => e.FatG)),
            });
        // The first day of the week or the month: PeriodGroupings.StartOf, as the database can calculate it.
        var groups = by == PeriodGrouping.Month
            ? days.GroupBy(d => new DateOnly(d.Date.Year, d.Date.Month, 1))
            : days.GroupBy(d => d.Date.AddDays(-(((int)d.Date.DayOfWeek + 6) % 7)));
        return await groups
            .OrderBy(g => g.Key)
            .Select(g => new FoodGroup(g.Key, g.Count(), g.Average(d => d.Kcal), g.Average(d => d.ProteinG), g.Average(d => d.CarbsG), g.Average(d => d.FatG)))
            .ToListAsync(ct);
    }

    /// <summary>The exercises the report is asked for.</summary>
    private static Expression<Func<SessionExercise, bool>> Passes(ReportQuery query) => e =>
        (query.Kind == null || e.Exercise.Category == query.Kind) && (query.Muscle == null || e.Exercise.PrimaryMuscle == query.Muscle);

    /// <param name="Exercises">Those that pass the filters.</param>
    private sealed record Workout(int Id, DateTimeOffset StartedAt, DateTimeOffset EndedAt, List<int> Exercises, List<LoggedSet> Sets);

    /// <summary>
    /// The finished workouts that started on a day of the period, by the date in the person's time zone. With a filter,
    /// those with a set of an exercise that passes it.
    /// </summary>
    private IQueryable<WorkoutSession> Finished(ReportQuery query, DateOnly from, DateOnly to, string timeZoneId)
    {
        var finished = db.Sessions.AsNoTracking()
            .Where(s => s.EndedAt != null
                && DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeBySystemTimeZoneId(s.StartedAt.UtcDateTime, timeZoneId)) >= from
                && DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeBySystemTimeZoneId(s.StartedAt.UtcDateTime, timeZoneId)) <= to);
        var passes = Passes(query);
        return query.Filtered ? finished.Where(s => s.Exercises.AsQueryable().Where(passes).Any(e => e.Sets.Any(x => !x.IsWarmup))) : finished;
    }

    private async Task<List<Workout>> WorkoutsAsync(ReportQuery query, DateOnly from, DateOnly to, string timeZoneId, CancellationToken ct)
    {
        var passes = Passes(query);
        var rows = await Finished(query, from, to, timeZoneId)
            .OrderBy(s => s.StartedAt)
            .Select(s => new
            {
                s.Id,
                s.StartedAt,
                s.EndedAt,
                Exercises = s.Exercises
                    .AsQueryable().Where(passes)
                    .Select(e => new { e.Id, Sets = e.Sets.Select(x => new { x.WeightKg, x.Reps, x.IsWarmup, x.DurationSeconds }).ToList() }).ToList(),
            })
            .ToListAsync(ct);
        return rows
            .Select(r => new Workout(r.Id, r.StartedAt, r.EndedAt!.Value, r.Exercises.Select(e => e.Id).ToList(),
                r.Exercises.SelectMany(e => e.Sets).Select(x => new LoggedSet(x.WeightKg, x.Reps, x.IsWarmup, x.DurationSeconds)).ToList()))
            .ToList();
    }

    private async Task<TrainingTotals> TotalsAsync(ReportQuery query, IReadOnlyList<Workout> workouts, CancellationToken ct)
    {
        var burned = await energy.ForAsync(workouts.Select(w => w.Id).ToList(), ct);

        return new TrainingTotals(
            workouts.Count,
            query.Timed ? TimeSpan.FromSeconds(workouts.Sum(w => w.Sets.Sum(s => s.DurationSeconds ?? 0)))
                : query.Filtered ? null
                : workouts.Aggregate(TimeSpan.Zero, (sum, w) => sum + EnergyBurned.CountedTime(w.EndedAt - w.StartedAt)),
            workouts.Sum(w => w.Sets.Count(s => !s.IsWarmup)),
            workouts.Sum(w => Tonnage.Of(w.Sets)),
            burned.Count == 0 ? null
                : query.Filtered ? workouts.Sum(w => w.Exercises.Sum(e => burned.GetValueOrDefault(w.Id)?.ByExercise.GetValueOrDefault(e) ?? 0))
                : burned.Values.Sum(b => b.Kcal));
    }

    /// <summary>What one workout adds to its week or month.</summary>
    private sealed class WorkoutSums
    {
        public DateOnly Date { get; init; }
        public decimal Kg { get; init; }
        public int Seconds { get; init; }
    }

    /// <summary>Workouts, kilograms (as in <see cref="Tonnage"/>) and logged time by week or month, added up by the database.</summary>
    private async Task<List<TrainingGroup>> TrainingGroupsAsync(ReportQuery query, DateOnly from, DateOnly to, string timeZoneId, CancellationToken ct)
    {
        var by = query.By == PeriodGrouping.Day ? PeriodGrouping.Week : query.By;
        var passes = Passes(query);
        var workouts = Finished(query, from, to, timeZoneId).Select(s => new WorkoutSums
        {
            Date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeBySystemTimeZoneId(s.StartedAt.UtcDateTime, timeZoneId)),
            Kg = s.Exercises
                .AsQueryable().Where(passes)
                .SelectMany(e => e.Sets).Where(x => !x.IsWarmup).Sum(x => x.WeightKg * x.Reps),
            Seconds = s.Exercises
                .AsQueryable().Where(passes)
                .SelectMany(e => e.Sets).Sum(x => x.DurationSeconds ?? 0),
        });
        var groups = by == PeriodGrouping.Month
            ? workouts.GroupBy(w => new DateOnly(w.Date.Year, w.Date.Month, 1))
            : workouts.GroupBy(w => w.Date.AddDays(-(((int)w.Date.DayOfWeek + 6) % 7)));
        var trained = await groups
            .Select(g => new { g.Key, Workouts = g.Count(), Kg = g.Sum(w => w.Kg), Seconds = g.Sum(w => w.Seconds) })
            .ToDictionaryAsync(g => g.Key, ct);
        return by.Between(from, to)
            .Select(start => trained.TryGetValue(start, out var g) ? new TrainingGroup(start, g.Workouts, g.Kg, g.Seconds) : new TrainingGroup(start, 0, 0, 0))
            .ToList();
    }
}
