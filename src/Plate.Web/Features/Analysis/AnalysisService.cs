using Plate.Core.Analysis;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Core.Time;
using Plate.Web.Data;
using Plate.Web.Features.Body;
using Plate.Web.Features.Food;
using Plate.Web.Features.Profile;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Features.Analysis;

/// <summary>Everything on the Analysis page. A figure is null when what it is calculated from hasn't been entered.</summary>
/// <param name="Weight">The last weigh-in; the index and the basal metabolic rate are for this weight.</param>
/// <param name="Category">Null for people under 20, whom the categories don't fit.</param>
/// <param name="Forecast">Null without a goal weight.</param>
public record AnalysisPage(
    UserProfile Profile,
    DateOnly Today,
    DayValue? Weight,
    decimal? Bmi,
    BmiCategory? Category,
    (decimal FromKg, decimal ToKg)? NormalWeight,
    int? BasalKcal,
    DailyTargets Targets,
    GoalForecast? Forecast,
    IReadOnlyList<Recommendation> Recommendations);

/// <summary>
/// The Analysis page and its recommendations, which Today and Progress show too (SPEC 5.13): reads the person's data and
/// hands it to the calculations in Plate.Core/Analysis.
/// No AI model and no other service takes part.
/// </summary>
public class AnalysisService(AppDbContext db, ProfileService profiles, BodyweightService bodyweights, NutritionTargets targets, FoodLogService food)
{
    /// <summary>Everything the page shows; a figure whose data is missing is null.</summary>
    public async Task<AnalysisPage> GetAsync(CancellationToken ct)
    {
        var profile = await profiles.GetAsync(ct);
        var today = await profiles.TodayAsync(ct);
        var daily = await targets.ForTodayAsync(ct);
        var weighIns = await WeighInsAsync(today, ct);
        DayValue? weight = weighIns.Count > 0 ? weighIns[^1] : null;
        var (bmi, adult) = Index(profile, today, weight);
        int? age = profile.BirthYear is { } born ? today.Year - born : null;
        int? basal = weight is { } w2 && profile is { Sex: { } sex, HeightCm: { } cm } && age is { } years
            ? BasalMetabolism.MifflinStJeor(sex, w2.Value, cm, years)
            : null;

        return new AnalysisPage(
            profile,
            today,
            weight,
            bmi,
            bmi is { } index && adult ? BodyMassIndex.Category(index) : null,
            profile.HeightCm is { } h && adult ? BodyMassIndex.NormalWeight(h) : null,
            basal,
            daily,
            profile is { Goal: not Goal.Maintain, GoalWeightKg: { } goalKg } ? GoalForecast.For(weighIns, today, profile.Goal, goalKg) : null,
            Recommendations.For(await InputAsync(profile, today, daily, weighIns, adult ? bmi : null, ct)));
    }

    /// <summary>Only the recommendations, for the other pages; <paramref name="daily"/> is today's target, which they already have.</summary>
    public async Task<IReadOnlyList<Recommendation>> RecommendationsAsync(DailyTargets daily, CancellationToken ct)
    {
        var profile = await profiles.GetAsync(ct);
        var today = await profiles.TodayAsync(ct);
        var weighIns = await WeighInsAsync(today, ct);
        var (bmi, adult) = Index(profile, today, weighIns.Count > 0 ? weighIns[^1] : null);
        return Recommendations.For(await InputAsync(profile, today, daily, weighIns, adult ? bmi : null, ct));
    }

    private async Task<List<DayValue>> WeighInsAsync(DateOnly today, CancellationToken ct) =>
        (await bodyweights.WeighInsAsync(ct)).Where(w => w.Date <= today).Select(w => new DayValue(w.Date, w.WeightKg)).ToList();

    /// <summary>The body mass index, and whether its categories fit the person: not under 20.</summary>
    private static (decimal? Bmi, bool Adult) Index(UserProfile profile, DateOnly today, DayValue? weight) => (
        weight is { } last && profile.HeightCm is { } height ? BodyMassIndex.Of(last.Value, height) : null,
        profile.BirthYear is not { } born || today.Year - born >= BodyMassIndex.AdultAge);

    /// <summary>The figures the rules look at: the last four weeks of weigh-ins and workouts, and the last seven full days of food.</summary>
    private async Task<RecommendationInput> InputAsync(
        UserProfile profile, DateOnly today, DailyTargets daily, IReadOnlyList<DayValue> weighIns, decimal? bmi, CancellationToken ct)
    {
        var logged = (await food.WeekBeforeAsync(today, ct)).Where(d => d.Totals.Kcal >= AdaptiveMaintenance.MinLoggedKcal).ToList();
        return new RecommendationInput(
            profile.Goal,
            profile.TargetRatePercentPerWeek,
            today,
            GoalKg: profile.GoalWeightKg,
            PlanDays: CutCheck.PlanSince(profile, today) is { } since ? today.DayNumber - since.DayNumber : null,
            OnDietBreak: CutCheck.OnBreak(profile, today),
            Bmi: bmi,
            Line: GoalForecast.RecentLine(weighIns, today),
            WeighIns: weighIns.Count(w => w.Date >= today.AddDays(-GoalForecast.WindowDays)),
            LoggedDays: logged.Count,
            Kcal: logged.Count > 0 ? logged.Average(d => d.Totals.Kcal) : null,
            TargetKcal: daily.Kcal,
            NeedKcal: daily.Estimate?.EstimatedTdeeKcal,
            FloorApplied: daily.FloorApplied,
            ProteinG: logged.Count > 0 ? logged.Average(d => d.Totals.ProteinG) : null,
            ProteinMinG: daily.Macros?.ProteinMinG,
            Workouts: await WorkoutsAsync(today.AddDays(1 - 7 * Recommendations.Weeks), profile.TimeZoneId, ct));
    }

    /// <summary>Finished workouts from <paramref name="from"/> on, by the date in the person's time zone.</summary>
    private async Task<int> WorkoutsAsync(DateOnly from, string timeZoneId, CancellationToken ct)
    {
        // A day earlier in UTC, which covers every time zone; the exact dates are compared below.
        var since = new DateTimeOffset(from.AddDays(-1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var starts = await db.Sessions.Where(s => s.EndedAt != null && s.StartedAt >= since).Select(s => s.StartedAt).ToListAsync(ct);
        return starts.Count(s => UserClock.Today(s, timeZoneId) >= from);
    }
}
