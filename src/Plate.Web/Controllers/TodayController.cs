using Plate.Core.Analysis;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Core.Training;
using Plate.Web.Features;
using Plate.Web.Features.Analysis;
using Plate.Web.Features.Body;
using Plate.Web.Features.Diagnostics;
using Plate.Web.Features.Food;
using Plate.Web.Features.Localization;
using Plate.Web.Features.Profile;
using Plate.Web.Features.Push;
using Plate.Web.Features.Training;
using Plate.Web.ViewModels;
using Microsoft.AspNetCore.Mvc;

namespace Plate.Web.Controllers;

[Route("today")]
public class TodayController(ProfileService profiles, BodyweightService bodyweights, BodyAnalytics body, TemplateService templates, SessionService sessions, FoodLogService food, NutritionTargets targets, Plate.Web.Features.Summary.WeeklySummaryService summaries, Plate.Web.Features.Feedback.Changelog changelog, AnalysisService analysis, PushKeys pushKeys) : Controller
{
    [HttpGet("")]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var profile = await profiles.GetAsync(ct);
        var today = await profiles.TodayAsync(ct);
        if (CutCheck.Sync(profile, today))
        {
            await profiles.UpdateAsync(_ => { }, ct);
        }

        var dailyTargets = await targets.ForTodayAsync(ct);
        // The week's food is only needed for a cut's check-ins.
        var cutChecks = profile.Goal == Goal.Cut
            ? CutCheck.For(profile, today, await bodyweights.WeighInsAsync(ct), (await food.WeekCardAsync(today, dailyTargets, ct))?.Week, dailyTargets.Macros)
            : [];
        var active = await sessions.GetActiveAsync(ct);
        var list = profile.ShowWorkoutsOnToday ? await templates.ListAsync(ct) : [];
        // One query serves both the next template (after the last one finished) and "Done today" (finished on the
        // user's day, in their time zone). Only when the recent ones are all freestyle is the last template looked up.
        var recent = await sessions.RecentFinishedAsync(5, ct);
        var lastTemplateId = recent.FirstOrDefault(s => s.TemplateId is not null)?.TemplateId
            ?? (recent.Count < 5 ? null : await sessions.LastCompletedTemplateIdAsync(ct));
        var templateHistory = list.Count > 0
            ? (await sessions.RecentTemplateHistoryAsync(NextWorkout.WeekdayWindowDays, ct))
                .Select(s => new CompletedTemplateSession(s.TemplateId, Plate.Core.Time.UserClock.Today(s.StartedAt, profile.TimeZoneId)))
                .ToList()
            : [];
        var nextId = NextWorkout.Pick(list.Select(t => new TemplateOrder(t.Id, t.SortOrder)).ToList(), lastTemplateId, today, templateHistory);
        var next = list.FirstOrDefault(t => t.Id == nextId);
        var day = await food.DayAsync(today, ct);
        var doneToday = active is not null ? [] : recent
            .Where(s => Plate.Core.Time.UserClock.Today(s.EndedAt!.Value, profile.TimeZoneId) == today)
            .ToList();
        var weights = await body.WeightAsync("4w", today, ct);
        ViewData["WhatsNew"] = await changelog.UnseenAsync(ct);
        // The first one to ask for the key makes it, and the warm-up at startup writes nothing.
        ViewData["PushKey"] = StartupWarmUp.IsWarmUpUser(HttpContext) ? null : await pushKeys.PublicKeyAsync(ct);

        return View(new TodayViewModel(
            profile.DisplayName,
            today,
            await bodyweights.GetForDayAsync(today, ct),
            await bodyweights.LatestAsync(ct),
            active,
            next,
            day.Totals,
            dailyTargets,
            weights.Points.TakeLast(15).ToList(),
            day.Quality,
            cutChecks,
            CutCheck.OnBreak(profile, today) ? profile.DietBreakUntil : null,
            await summaries.StateAsync(ct),
            doneToday,
            Recommendations.ForToday(await analysis.RecommendationsAsync(dailyTargets, ct), cutChecks, CutCheck.Dismissed(profile, today), profile.ShowWorkoutsOnToday),
            profile.ShowWorkoutsOnToday,
            next is null ? 0 : TemplateLength.Minutes(next, profile)));
    }

    /// <summary>Writes last week's summary when Today had none to show (SPEC 6.5); empty when it can't.</summary>
    [HttpGet("weekly-summary")]
    [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting(RateLimits.AiWeekly)]
    public async Task<IActionResult> WeeklySummary(CancellationToken ct) =>
        await summaries.WriteAsync(ct) is { } summary ? PartialView("_WeeklySummary", summary) : Content("");

    [HttpPost("cut/break")]
    public async Task<IActionResult> StartBreak(CancellationToken ct)
    {
        var today = await profiles.TodayAsync(ct);
        await targets.CaptureHistoryAsync(ct);
        await profiles.UpdateAsync(p =>
        {
            if (p.Goal != Goal.Cut)
            {
                throw new ValidationException("A diet break pauses a cut.");
            }

            CutCheck.StartBreak(p, today);
        }, ct);
        return Redirect("/today");
    }

    [HttpPost("cut/end-break")]
    public async Task<IActionResult> EndBreak(CancellationToken ct)
    {
        var today = await profiles.TodayAsync(ct);
        await targets.CaptureHistoryAsync(ct);
        await profiles.UpdateAsync(p => CutCheck.EndBreak(p, today), ct);
        return Redirect("/today");
    }

    [HttpPost("cut/dismiss")]
    public async Task<IActionResult> DismissCutChecks(CancellationToken ct)
    {
        var today = await profiles.TodayAsync(ct);
        await profiles.UpdateAsync(p => p.CutCheckDismissedUntil = CutCheck.DismissedUntil(today), ct);
        return Redirect("/today");
    }

    /// <summary>"I don't track workouts": Today stops suggesting them, until Settings, Undo, a new template or a started workout says otherwise.</summary>
    [HttpPost("workouts/hide")]
    public async Task<IActionResult> HideWorkouts(CancellationToken ct)
    {
        await profiles.UpdateAsync(p => p.ShowWorkoutsOnToday = false, ct);
        TempData.Undo("Workouts are hidden on Today.", "/today/workouts/show");
        return Redirect("/today");
    }

    [HttpPost("workouts/show")]
    public async Task<IActionResult> ShowWorkouts(CancellationToken ct)
    {
        await profiles.UpdateAsync(p => p.ShowWorkoutsOnToday = true, ct);
        return Redirect("/today");
    }

    [HttpPost("whats-new/dismiss")]
    public async Task<IActionResult> DismissWhatsNew(CancellationToken ct)
    {
        await changelog.DismissAsync(ct);
        return Request.Headers.ContainsKey("HX-Request") ? Content("") : Redirect("/today");
    }

    [HttpPost("weight")]
    public async Task<IActionResult> Weight(decimal weightKg, CancellationToken ct)
    {
        await bodyweights.SetAsync(await profiles.TodayAsync(ct), weightKg, ct);
        return Redirect("/today");
    }
}
