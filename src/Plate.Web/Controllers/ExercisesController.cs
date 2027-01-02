using Plate.Web.Features.Localization;
using Plate.Core.Text;
using Plate.Web.Features;
using Plate.Web.Features.Analytics;
using Plate.Web.Features.Profile;
using Plate.Web.Features.Training;
using Plate.Web.ViewModels;
using Microsoft.AspNetCore.Mvc;

namespace Plate.Web.Controllers;

[Route("train/exercises")]
public class ExercisesController(ExerciseService exercises, ExerciseSettingsService settings, ProfileService profiles, TrainingAnalytics analytics, SessionService sessions) : Controller
{
    /// <summary>Every exercise to choose from, the shared library and the user's own; each opens its page.</summary>
    [HttpGet("")]
    public async Task<IActionResult> Index(CancellationToken ct) => View(await exercises.ListAsync(ct));

    /// <summary>How an exercise is done and which muscles it works.</summary>
    /// <param name="returnUrl">The workout it was opened from, for Back; an address outside the app is ignored.</param>
    [HttpGet("{id:int}")]
    public async Task<IActionResult> Show(int id, string? returnUrl, CancellationToken ct) =>
        View(new ExerciseViewModel(await exercises.GetAsync(id, ct), Url.IsLocalUrl(returnUrl) ? returnUrl : null));

    /// <summary>What the account did with it before, loaded into the exercise sheet over a running workout.</summary>
    /// <param name="oneSided">As the card counts it; workouts done the other way have a history of their own.</param>
    /// <param name="load">As the card counts dumbbells, so the best weights are in what gets typed there.</param>
    [HttpGet("{id:int}/history")]
    public async Task<IActionResult> History(int id, bool? oneSided, Plate.Core.Domain.DumbbellLoad? load, CancellationToken ct)
    {
        if (!ModelState.IsValid) return BadRequest();
        var exercise = await exercises.GetAsync(id, ct);
        var profile = await profiles.GetAsync(ct);
        var (history, otherWay) = await analytics.HistoryAsync(exercise, oneSided, load, ct);
        var increment = (await settings.GetAsync(id, ct))?.WeightIncrementKg ?? profile.DefaultWeightIncrementKg;
        return PartialView("_History", new ExerciseHistoryViewModel(exercise, history, await profiles.TodayAsync(ct), profile.TrackRpe, increment, otherWay));
    }

    /// <summary>The exercise settings form (note, weight increase, bar), loaded into the exercise sheet.</summary>
    [HttpGet("{id:int}/settings")]
    public async Task<IActionResult> Settings(int id, string? returnUrl, CancellationToken ct)
    {
        var profile = await profiles.GetAsync(ct);
        return PartialView("_ExerciseSettingsForm", new ExerciseSettingsFormViewModel(
            await exercises.GetAsync(id, ct), await settings.GetAsync(id, ct), profile.BarWeightKg, profile.DefaultWeightIncrementKg, Url.SafeReturnUrl(returnUrl)));
    }

    [HttpPost("{id:int}/settings")]
    public async Task<IActionResult> Save(int id, string? note, decimal? barWeightKg, decimal? weightIncrementKg, Plate.Core.Domain.DumbbellLoad? dumbbellLoad, bool? oneSided, string? returnUrl, CancellationToken ct)
    {
        await settings.SaveAsync(id, note, barWeightKg, weightIncrementKg, ct, dumbbellLoad, oneSided);
        var (applied, slot) = await sessions.ApplyCountingAsync(id, ct);
        if (!applied)
        {
            TempData.Info(new LocalText("This workout already has sets of it, so the change starts with the next one."));
        }

        var back = Url.SafeReturnUrl(returnUrl);
        // Back in the workout, its card is the one that stays open.
        if (slot is not null && back.StartsWith("/train/sessions/", StringComparison.Ordinal)) TempData.Focus($"ex-{slot}");
        return Redirect(back);
    }
}
