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
/// The Analysis page (SPEC 14.7): reads the person's data and hands it to the calculations in Plate.Core/Analysis.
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
        var weighIns = (await bodyweights.WeighInsAsync(ct)).Where(w => w.Date <= today).Select(w => new DayValue(w.Date, w.WeightKg)).ToList();
        DayValue? weight = weighIns.Count > 0 ? weighIns[^1] : null;
        int? age = profile.BirthYear is { } born ? today.Year - born : null;

        decimal? bmi = weight is { } w1 && profile.HeightCm is { } height ? BodyMassIndex.Of(w1.Value, height) : null;
        var adult = age is null or >= BodyMassIndex.AdultAge;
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

    /// <summary>The figures the rules look at: the last four weeks of weigh-ins and workouts, and the last seven full days of food.</summary>
    private async Task<RecommendationInput> InputAsync(
        UserProfile profile, DateOnly today, DailyTargets daily, IReadOnlyList<DayValue> weighIns, decimal? bmi, CancellationToken ct)
    {
        var logged = (await food.WeekBeforeAsync(today, ct)).Where(d => d.Totals.Kcal >= AdaptiveMaintenance.MinLoggedKcal).ToList();
        // A cut also starts again after a diet break; the later of the two days is the one the plan has been the same since.
        var planSince = new[] { profile.GoalChangedOn, profile.CutStartedOn }.Max();
        return new RecommendationInput(
            profile.Goal,
            profile.TargetRatePercentPerWeek,
            today,
            GoalKg: profile.GoalWeightKg,
            PlanDays: planSince is { } since ? today.DayNumber - since.DayNumber : null,
            OnDietBreak: CutCheck.OnBreak(profile, today),
            Bmi: bmi,
            Line: GoalForecast.RecentLine(weighIns, today),
            WeighIns: weighIns.Count(w => w.Date >= today.AddDays(-GoalForecast.WindowDays)),
            LoggedDays: logged.Count,
            Kcal: logged.Count > 0 ? logged.Average(d => d.Totals.Kcal) : null,
            TargetKcal: daily.Kcal,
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
