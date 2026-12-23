using Plate.Core.Analysis;
using Plate.Core.Analytics;
using Plate.Core.Nutrition;
using Plate.Core.Text;
using Plate.Core.Time;
using Plate.Core.Training;
using Plate.Web.Data;
using Plate.Web.Features.Body;
using Plate.Web.Features.Food;
using Plate.Web.Features.Profile;
using Plate.Web.Features.Training;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Features.Analysis;

/// <summary>What was trained in a period.</summary>
/// <param name="Duration">A workout left open counts as at most <see cref="EnergyBurned.LongestWorkout"/>, as in the calories.</param>
/// <param name="TonnageKg">Weight × repetitions of the working sets.</param>
/// <param name="BurnedKcal">Null when no weight was ever measured.</param>
public record TrainingTotals(int Workouts, TimeSpan Duration, int WorkingSets, decimal TonnageKg, int? BurnedKcal);

/// <summary>The figures over the period's values (SPEC 14.7); null for what wasn't recorded in it.</summary>
/// <param name="BalanceKcal">The mean of the days that also have a daily need.</param>
public record PeriodStatistics(SampleSummary? WeightKg, SampleSummary? Kcal, SampleSummary? ProteinG, SampleSummary? CarbsG, SampleSummary? FatG, decimal? BalanceKcal);

/// <summary>The training volume of a week, by its Monday.</summary>
public record WeekTonnage(DateOnly Monday, decimal Kg);

/// <summary>The report for a period (SPEC 14.10), both ends included.</summary>
/// <param name="Error">Why the period asked for can't be shown; then the default one is.</param>
/// <param name="Average">The 7-day average on each day with a weigh-in, counted also from the days before the period.</param>
/// <param name="Line">The regression line through the period's weigh-ins; null with fewer than <see cref="ReportService.MinForLine"/>.</param>
/// <param name="Days">Every day of the period with its food; null values where nothing was logged.</param>
/// <param name="Logged">The days the food statistics are over: with enough logged, and not today, which isn't over yet.</param>
/// <param name="Weeks">Every week of the period, also those without a workout.</param>
public record PeriodReport(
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
    TrainingTotals Training,
    IReadOnlyList<WeekTonnage> Weeks)
{
    /// <summary>Eaten minus the daily need in force that day; null when either isn't known.</summary>
    public static decimal? Balance(CalorieDay day) => day is { Kcal: { } kcal, MaintenanceKcal: { } need } ? kcal - need : null;
}

/// <summary>Reads a period's weigh-ins, food and workouts for the report; the statistics are in Plate.Core/Analysis.</summary>
public class ReportService(AppDbContext db, ProfileService profiles, BodyweightService bodyweights, BodyAnalytics body, WorkoutEnergy energy)
{
    /// <summary>The default period is this many days before today and today, the same as the forecast's.</summary>
    public const int DefaultDays = GoalForecast.WindowDays;
    public const int MaxDays = 366;
    public const int MinForLine = 3;

    /// <summary>The report between two dates; without them, the last four weeks and today.</summary>
    public async Task<PeriodReport> GetAsync(DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        var profile = await profiles.GetAsync(ct);
        var today = await profiles.TodayAsync(ct);
        var (first, last, error) = Period(from, to, today);

        // The average needs the days before the period too, so it is calculated over everything and then cut.
        var allWeighIns = (await bodyweights.WeighInsAsync(ct)).Select(w => new DayValue(w.Date, w.WeightKg)).ToList();
        bool InPeriod(DayValue v) => v.Date >= first && v.Date <= last;
        var weighIns = allWeighIns.Where(InPeriod).ToList();
        var days = await body.DaysAsync(first, last, ct);
        var logged = days.Where(d => d.Kcal >= AdaptiveMaintenance.MinLoggedKcal && d.Date < today).ToList();
        var workouts = await WorkoutsAsync(first, last, profile.TimeZoneId, ct);

        return new PeriodReport(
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
            await TotalsAsync(workouts, ct),
            Weeks(workouts, first, last));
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
            balances.Count > 0 ? balances.Average() : null);
    }

    private sealed record Workout(DateOnly Date, DateTimeOffset StartedAt, DateTimeOffset EndedAt, List<LoggedSet> Sets);

    /// <summary>The finished workouts that started on a day of the period, by the date in the person's time zone.</summary>
    private async Task<List<Workout>> WorkoutsAsync(DateOnly from, DateOnly to, string timeZoneId, CancellationToken ct)
    {
        // A day more on both sides in UTC, which covers every time zone; the exact dates are compared below.
        var since = new DateTimeOffset(from.AddDays(-1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var until = new DateTimeOffset(to.AddDays(2).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var rows = await db.Sessions.AsNoTracking()
            .Where(s => s.EndedAt != null && s.StartedAt >= since && s.StartedAt < until)
            .OrderBy(s => s.StartedAt)
            .Select(s => new { s.StartedAt, s.EndedAt, Sets = s.Exercises.SelectMany(e => e.Sets).Select(x => new { x.WeightKg, x.Reps, x.IsWarmup }).ToList() })
            .ToListAsync(ct);
        return rows
            .Select(r => new Workout(UserClock.Today(r.StartedAt, timeZoneId), r.StartedAt, r.EndedAt!.Value,
                r.Sets.Select(x => new LoggedSet(x.WeightKg, x.Reps, x.IsWarmup)).ToList()))
            .Where(w => w.Date >= from && w.Date <= to)
            .ToList();
    }

    private async Task<TrainingTotals> TotalsAsync(IReadOnlyList<Workout> workouts, CancellationToken ct)
    {
        int? burned = null;
        foreach (var w in workouts)
        {
            if (await energy.KcalAsync(w.StartedAt, w.EndedAt, ct) is { } kcal)
            {
                burned = (burned ?? 0) + kcal;
            }
        }

        return new TrainingTotals(
            workouts.Count,
            workouts.Aggregate(TimeSpan.Zero, (sum, w) => sum + EnergyBurned.CountedTime(w.EndedAt - w.StartedAt)),
            workouts.Sum(w => w.Sets.Count(s => !s.IsWarmup)),
            workouts.Sum(w => Tonnage.Of(w.Sets)),
            burned);
    }

    private static List<WeekTonnage> Weeks(IReadOnlyList<Workout> workouts, DateOnly from, DateOnly to)
    {
        var byWeek = workouts.ToLookup(w => IsoWeek.Of(w.Date).Monday);
        var weeks = new List<WeekTonnage>();
        for (var monday = IsoWeek.Of(from).Monday; monday <= to; monday = monday.AddDays(7))
        {
            weeks.Add(new WeekTonnage(monday, byWeek[monday].Sum(w => Tonnage.Of(w.Sets))));
        }

        return weeks;
    }
}
