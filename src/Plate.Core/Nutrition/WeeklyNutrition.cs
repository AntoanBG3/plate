namespace Plate.Core.Nutrition;

/// <summary>One day's totals and how much of its fiber and saturated fat is known.</summary>
public record DaySummary(DateOnly Date, Totals Totals, DayQuality Quality);

/// <summary>Averages over the logged days of the week before today, judged against today's targets (SPEC 5.8).</summary>
/// <param name="FiberDays">Days whose fiber was known well enough to average; <see cref="FiberG"/> is over these only.</param>
/// <param name="SaturatedFatDays">The same for saturated fat.</param>
/// <param name="KcalDays">Logged days within 10% of the calorie target; 0 when no target was given.</param>
/// <param name="CarbsDays">Logged days with carbs inside their range.</param>
/// <param name="FatDays">Logged days with fat inside its range (<see cref="FatFloorDays"/> only checks the floor).</param>
/// <param name="FiberMinDays">Of <see cref="FiberDays"/>, the days fiber reached its minimum.</param>
/// <param name="SaturatedFatMaxDays">Of <see cref="SaturatedFatDays"/>, the days saturated fat stayed at or under its maximum.</param>
public record WeekSummary(
    int LoggedDays,
    decimal Kcal,
    decimal ProteinG,
    decimal FatG,
    decimal CarbsG,
    int ProteinMinDays,
    int FatFloorDays,
    decimal? FiberG,
    int FiberDays,
    decimal? SaturatedFatG,
    int SaturatedFatDays,
    int KcalDays = 0,
    int CarbsDays = 0,
    int FatDays = 0,
    int FiberMinDays = 0,
    int SaturatedFatMaxDays = 0);

/// <summary>The averages of the last 7 full days (SPEC 5.8).</summary>
public static class WeeklyNutrition
{
    public const int Days = 7;
    public const int MinLoggedDays = 3;

    /// <summary>A day's calories count as on target within this share of it either way; the app has no other tolerance.</summary>
    public const decimal KcalTolerance = 0.10m;

    /// <summary>Null with fewer than <see cref="MinLoggedDays"/> logged days in the 7 days ending yesterday.</summary>
    public static WeekSummary? Calculate(IEnumerable<DaySummary> days, MacroTarget targets, DateOnly today, int? targetKcal = null) =>
        Between(days, targets, today.AddDays(-Days), today, targetKcal);

    /// <summary>The same for the days from <paramref name="from"/> up to, not including, <paramref name="until"/>.</summary>
    public static WeekSummary? Between(IEnumerable<DaySummary> days, MacroTarget targets, DateOnly from, DateOnly until, int? targetKcal = null)
    {
        var logged = days
            .Where(d => d.Date < until && d.Date >= from && d.Totals.Kcal >= AdaptiveMaintenance.MinLoggedKcal)
            .ToList();
        if (logged.Count < MinLoggedDays)
        {
            return null;
        }

        var fiber = logged.Where(d => d.Quality.FiberComplete && d.Quality.FiberG is not null).ToList();
        var saturated = logged.Where(d => d.Quality.SaturatedFatComplete && d.Quality.SaturatedFatG is not null).ToList();
        return new WeekSummary(
            logged.Count,
            R(logged.Average(d => d.Totals.Kcal)),
            R(logged.Average(d => d.Totals.ProteinG)),
            R(logged.Average(d => d.Totals.FatG)),
            R(logged.Average(d => d.Totals.CarbsG)),
            logged.Count(d => Shown(d.Totals.ProteinG) >= targets.ProteinMinG),
            logged.Count(d => Shown(d.Totals.FatG) >= targets.FatMinG),
            fiber.Count > 0 ? R(fiber.Average(d => d.Quality.FiberG!.Value)) : null,
            fiber.Count,
            saturated.Count > 0 ? R(saturated.Average(d => d.Quality.SaturatedFatG!.Value)) : null,
            saturated.Count,
            targetKcal is int kcal and > 0 ? logged.Count(d => Math.Abs(Shown(d.Totals.Kcal) - kcal) <= kcal * KcalTolerance) : 0,
            logged.Count(d => Shown(d.Totals.CarbsG) >= targets.CarbsMinG && Shown(d.Totals.CarbsG) <= targets.CarbsMaxG),
            logged.Count(d => Shown(d.Totals.FatG) >= targets.FatMinG && Shown(d.Totals.FatG) <= targets.FatMaxG),
            fiber.Count(d => Shown(d.Quality.FiberG!.Value) >= targets.FiberMinG),
            saturated.Count(d => Shown(d.Quality.SaturatedFatG!.Value) <= targets.SaturatedFatMaxG));
    }

    /// <summary>A day's total as the Food day shows it, so a day that reads "240 g" there counts as 240 here.</summary>
    private static decimal Shown(decimal value) => Math.Round(value);

    private static decimal R(decimal value) => Math.Round(value, 0, MidpointRounding.AwayFromZero);
}
