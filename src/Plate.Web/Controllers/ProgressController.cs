using Plate.Web.Features.Analysis;
using Plate.Web.Features.Analytics;
using Plate.Web.Features.Body;
using Plate.Web.Features.Food;
using Plate.Web.Features.Profile;
using Plate.Web.Features.Localization;
using Plate.Web.ViewModels;
using Microsoft.AspNetCore.Mvc;

namespace Plate.Web.Controllers;

[Route("progress")]
public class ProgressController(TrainingAnalytics analytics, BodyAnalytics body, ProfileService profiles, FoodLogService food, NutritionTargets targets, AnalysisService analysis, ReportService reports, Localizer localizer) : Controller
{
    [HttpGet("")]
    public async Task<IActionResult> Index(int? exerciseId, string? range, CancellationToken ct)
    {
        var exercises = (await analytics.ExercisesWithHistoryAsync(ct))
            .OrderBy(e => localizer.Exercise(e.Name, e.IsCustom, e.NameBg), StringComparer.Create(Localizer.DateCulture, true))
            .ToList();
        var selected = exercises.FirstOrDefault(e => e.Id == exerciseId)
            ?? exercises.FirstOrDefault(e => e.HasE1rm) ?? exercises.FirstOrDefault();
        var series = selected is null ? [] : await analytics.E1rmSeriesAsync(selected.Id, ct);
        var today = await profiles.TodayAsync(ct);
        var daily = await targets.ForTodayAsync(ct);
        var calories = await body.CaloriesAsync(today, ct);
        return View(new ProgressViewModel(
            exercises,
            selected,
            series,
            await analytics.VolumeAsync(ct),
            await body.WeightAsync(range, today, ct),
            calories,
            await food.WeekCardAsync(today, daily, ct),
            await analysis.RecommendationsAsync(daily, ct),
            await reports.GetAsync(new ReportQuery(From: calories[0].Date), ct)));
    }
}
