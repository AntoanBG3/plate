using System.Globalization;
using Plate.Core.Analysis;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Core.Text;
using Plate.Core.Time;
using Plate.Core.Training;
using Plate.Web.Data;
using Plate.Web.Features.Body;
using Plate.Web.Features.Food;
using Plate.Web.Features.Profile;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Features.Analysis;

/// <summary>What the report is asked for (SPEC 5.14), as it is in the address.</summary>
/// <param name="From">The first day; four weeks before the last one when left out.</param>
/// <param name="To">The last day; today when left out or in the future.</param>
/// <param name="By">What the charts and the table put the days together by.</param>
/// <param name="Muscle">Only the exercises with this main muscle; it is only about the training.</param>
public record ReportQuery(DateOnly? From = null, DateOnly? To = null, PeriodGrouping By = PeriodGrouping.Day, Muscle? Muscle = null)
{
    /// <summary>The query part of the address of the same report with other dates.</summary>
    public string ToQueryString(DateOnly from, DateOnly to)
    {
        var inv = CultureInfo.InvariantCulture;
        return $"from={from.ToString("yyyy-MM-dd", inv)}&to={to.ToString("yyyy-MM-dd", inv)}&by={By}" + (Muscle is { } muscle ? $"&muscle={muscle}" : "");
    }
}

/// <summary>What was trained in a period.</summary>
/// <param name="Duration">Added up as in <see cref="WorkoutTime"/>. Null for one muscle, since the time of an exercise isn't known.</param>
/// <param name="TonnageKg">Weight × repetitions of the working sets.</param>
public record TrainingTotals(int Workouts, TimeSpan? Duration, int WorkingSets, decimal TonnageKg);

/// <summary>The figures over the period's values; null for what wasn't recorded in it.</summary>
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

/// <summary>The food of a day, a week or a month: a day's average over its <paramref name="Days"/> with enough logged.</summary>
/// <param name="Start">Its first day, which can be before the period; only the days of the period count.</param>
public record FoodGroup(DateOnly Start, int Days, decimal Kcal, decimal ProteinG, decimal CarbsG, decimal FatG);

/// <summary>The training of a week or a month, by its first day.</summary>
public record TrainingGroup(DateOnly Start, int Workouts, decimal TonnageKg);

/// <summary>The report for a period (SPEC 5.14), both ends included.</summary>
/// <param name="Error">Why the period asked for can't be shown; then the default one is.</param>
/// <param name="Average">The 7-day average on each day with a weigh-in, counted also from the days before the period.</param>
/// <param name="Line">The regression line through the period's weigh-ins; null with fewer than <see cref="ReportService.MinForLine"/>.</param>
/// <param name="Days">Every day of the period with its food; null values where nothing was logged.</param>
/// <param name="Logged">The days the food statistics are over: with enough logged, and not today, which isn't over yet.</param>
/// <param name="FoodGroups">The days, weeks or months with a day in <paramref name="Logged"/>.</param>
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
    IReadOnlyList<TrainingGroup> TrainingGroups,
    IReadOnlyList<FoodDay> Notes)
{
    /// <summary>Eaten minus the daily need in force that day; null when either isn't known.</summary>
    public static decimal? Balance(CalorieDay day) => day is { Kcal: { } kcal, MaintenanceKcal: { } need } ? kcal - need : null;

    /// <summary>Eaten minus the target in force that day; null when either isn't known.</summary>
    public static decimal? OffTarget(CalorieDay day) => day is { Kcal: { } kcal, TargetKcal: { } target } ? kcal - target : null;
}

/// <summary>Reads a period's weigh-ins, food and workouts for the report; the calculations are in Plate.Core.</summary>
public class ReportService(AppDbContext db, ProfileService profiles, BodyweightService bodyweights, BodyAnalytics body)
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
        var workouts = await WorkoutsAsync(query.Muscle, first, last, profile.TimeZoneId, ct);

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
            FoodGroups(query.By, logged),
            new TrainingTotals(
                workouts.Count,
                query.Muscle is null ? workouts.Aggregate(TimeSpan.Zero, (sum, w) => sum + w.Time) : null,
                workouts.Sum(w => w.Sets.Count(s => !s.IsWarmup)),
                workouts.Sum(w => Tonnage.Of(w.Sets))),
            TrainingGroups(query.By == PeriodGrouping.Day ? PeriodGrouping.Week : query.By, first, last, workouts),
            query.By == PeriodGrouping.Day || !profile.HiddenFeatures.Enabled(HiddenFeatures.DayNotes) ? [] :
                await db.FoodDays.AsNoTracking().Where(d => d.Date >= first && d.Date <= last && d.Note != null && d.Note != "")
                    .OrderBy(d => d.Date).ToListAsync(ct));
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

    private static List<FoodGroup> FoodGroups(PeriodGrouping by, IReadOnlyList<CalorieDay> logged) => logged
        .GroupBy(d => by.StartOf(d.Date))
        .OrderBy(g => g.Key)
        .Select(g => new FoodGroup(g.Key, g.Count(), g.Average(d => d.Kcal!.Value), g.Average(d => d.ProteinG!.Value), g.Average(d => d.CarbsG!.Value), g.Average(d => d.FatG!.Value)))
        .ToList();

    private static List<TrainingGroup> TrainingGroups(PeriodGrouping by, DateOnly from, DateOnly to, IReadOnlyList<Workout> workouts)
    {
        var trained = workouts.ToLookup(w => by.StartOf(w.Date));
        return by.Between(from, to).Select(start => new TrainingGroup(start, trained[start].Count(), trained[start].Sum(w => Tonnage.Of(w.Sets)))).ToList();
    }

    /// <param name="Date">The day it started, in the person's time zone.</param>
    /// <param name="Sets">Those that count for the report: of every exercise, or of one muscle.</param>
    private sealed record Workout(DateOnly Date, TimeSpan Time, List<LoggedSet> Sets);

    /// <summary>
    /// The finished workouts that started on a day of the period. For one muscle, those with a working set of an exercise
    /// whose main muscle it is.
    /// </summary>
    private async Task<List<Workout>> WorkoutsAsync(Muscle? muscle, DateOnly from, DateOnly to, string timeZoneId, CancellationToken ct)
    {
        // A day more on both sides in UTC, which covers every time zone; the exact dates are compared below.
        var since = new DateTimeOffset(from.AddDays(-1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var until = new DateTimeOffset(to.AddDays(2).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var rows = await db.Sessions
            .Where(s => s.EndedAt != null && s.StartedAt >= since && s.StartedAt < until)
            .OrderBy(s => s.StartedAt)
            .Select(s => new
            {
                s.StartedAt,
                s.EndedAt,
                Sets = s.Exercises.Where(e => muscle == null || e.Exercise.PrimaryMuscle == muscle)
                    .SelectMany(e => e.Sets).Select(x => new LoggedSet(x.WeightKg, x.Reps, x.IsWarmup, x.Seconds, x.Rpe, x.RepsRight,
                    new LoadRules(x.SessionExercise.BodyweightShare, x.SessionExercise.BodyweightKg, x.SessionExercise.IsAssisted,
                        x.SessionExercise.DumbbellLoad, x.SessionExercise.IsUnilateral))).ToList(),
            })
            .ToListAsync(ct);
        return rows
            .Select(r => new Workout(UserClock.Today(r.StartedAt, timeZoneId), WorkoutTime.Counted(r.StartedAt, r.EndedAt!.Value),
                r.Sets))
            .Where(w => w.Date >= from && w.Date <= to && (muscle is null || w.Sets.Any(s => !s.IsWarmup)))
            .ToList();
    }
}
