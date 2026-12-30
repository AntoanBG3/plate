using Microsoft.EntityFrameworkCore;
using Plate.Core.Admin;
using Plate.Core.Domain;
using Plate.Web.Data;
using Plate.Web.Features.Counting;
using Plate.Web.Features.Profile;

namespace Plate.Web.Features.Admin;

/// <param name="Name">One of the app's own words: "food.text", "openfoodfacts".</param>
public record CountedTotal(string Name, long Count, long Failures, long DurationMs);

/// <param name="Foods">The ways of adding food that were used, the most used first.</param>
/// <param name="Counting">False when the daily totals are turned off, so nothing new is counted.</param>
public record AppUsage(IReadOnlyList<UseWeek> Weeks, IReadOnlyList<CountedTotal> Foods, bool Counting);

/// <param name="Counting">As in <see cref="AppUsage"/>.</param>
public record ServiceUsage(IReadOnlyList<CountedTotal> Services, bool Counting);

/// <param name="Recorded">The first day calls were recorded, when that is after the start of last month.</param>
public record MonthSpending(AiSpending Spending, DateOnly? Recorded);

/// <summary>
/// How much the app is used and what its models cost, for the admin area (SPEC 12). Only counts and money leave this class,
/// never who did something or what it was. Reads ignore the user filters, so this is only for controllers under the admin policy.
/// </summary>
public class UsageAdmin(AppDbContext db, UserTime zone, DailyTotals totals, TimeProvider time)
{
    /// <summary>The weeks the page of the app's use goes back.</summary>
    public const int Weeks = 8;

    /// <summary>The days the ways of adding food and the outside services are added up over.</summary>
    public const int TotalDays = 28;

    /// <summary>The last seven days, for the System place.</summary>
    public async Task<UseWeek> WeekAsync(CancellationToken ct) => (await WeeksAsync(1, ct))[0];

    public async Task<AppUsage> ReadAsync(CancellationToken ct) =>
        new(await WeeksAsync(Weeks, ct), await TotalsAsync(TotalKind.Feature, ct), totals.Enabled);

    /// <summary>The requests to outside services, with how many failed, the most asked first.</summary>
    public async Task<ServiceUsage> ServicesAsync(CancellationToken ct) => new(await TotalsAsync(TotalKind.External, ct), totals.Enabled);

    private async Task<List<CountedTotal>> TotalsAsync(TotalKind kind, CancellationToken ct)
    {
        // The totals' days are UTC ones.
        var from = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime).AddDays(1 - TotalDays);
        var counted = await db.DailyTotals.AsNoTracking().Where(t => t.Day >= from && t.Kind == kind)
            .GroupBy(t => t.Name)
            .Select(g => new CountedTotal(g.Key, g.Sum(t => t.Count), g.Sum(t => t.Failures), g.Sum(t => t.DurationMs)))
            .ToListAsync(ct);
        return [.. counted.OrderByDescending(t => t.Count).ThenBy(t => t.Name, StringComparer.Ordinal)];
    }

    private async Task<List<UseWeek>> WeeksAsync(int weeks, CancellationToken ct)
    {
        var today = await TodayAsync();
        var from = today.AddDays(1 - 7 * weeks);
        var events = new List<UseEvent>();
        events.AddRange((await db.FoodLog.IgnoreQueryFilters().Where(e => e.Date >= from && e.DeletedAt == null)
            .Select(e => new { e.UserId, e.Date, e.Meal }).Distinct().ToListAsync(ct)).Select(e => new UseEvent(e.UserId, e.Date, UseKind.Meal)));
        events.AddRange((await db.Bodyweights.IgnoreQueryFilters().Where(b => b.Date >= from)
            .Select(b => new { b.UserId, b.Date }).ToListAsync(ct)).Select(b => new UseEvent(b.UserId, b.Date, UseKind.WeighIn)));
        // A day earlier in UTC than any zone's first day; what is too early then falls outside the weeks.
        var since = new DateTimeOffset(from.AddDays(-1), TimeOnly.MinValue, TimeSpan.Zero);
        var workouts = await db.Sessions.IgnoreQueryFilters()
            .Where(s => s.StartedAt >= since && s.Exercises.Any(e => e.DeletedAt == null && e.Sets.Any(x => x.DeletedAt == null)))
            .Select(s => new { s.UserId, s.StartedAt }).ToListAsync(ct);
        foreach (var w in workouts)
        {
            events.Add(new UseEvent(w.UserId, await DayAsync(w.StartedAt), UseKind.Workout));
        }

        return AppUse.Weeks(events, today, weeks);
    }

    /// <summary>This month's spending against last month's, from the calls made for an account (SPEC 11).</summary>
    public async Task<MonthSpending> SpendingAsync(CancellationToken ct)
    {
        var today = await TodayAsync();
        var from = AiSpending.From(today);
        var since = new DateTimeOffset(from.AddDays(-1), TimeOnly.MinValue, TimeSpan.Zero);
        var calls = await db.AiCalls.IgnoreQueryFilters().Where(c => c.At >= since)
            .Select(c => new { c.At, c.Task, c.Model, c.Cost, c.Failed }).ToListAsync(ct);
        var spent = new List<AiSpend>(calls.Count);
        foreach (var c in calls)
        {
            spent.Add(new AiSpend(await DayAsync(c.At), c.Task, c.Model, c.Cost ?? 0, c.Failed));
        }

        var first = await db.AiCalls.IgnoreQueryFilters().MinAsync(c => (DateTimeOffset?)c.At, ct);
        var recorded = first is { } at ? await DayAsync(at) : (DateOnly?)null;
        return new MonthSpending(AiSpending.Of(spent, today), recorded > from ? recorded : null);
    }

    private Task<DateOnly> TodayAsync() => DayAsync(time.GetUtcNow());

    private async Task<DateOnly> DayAsync(DateTimeOffset at) => DateOnly.FromDateTime((await zone.LocalAsync(at)).DateTime);
}
