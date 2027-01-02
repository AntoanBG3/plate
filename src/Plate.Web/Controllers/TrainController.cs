using Plate.Core.Domain;
using Plate.Core.Training;
using Plate.Web.Features;
using Plate.Core.Text;
using Plate.Web.Features.Analytics;
using Plate.Web.Features.Localization;
using Plate.Web.Features.Profile;
using Plate.Web.Features.Training;
using Plate.Web.ViewModels;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Plate.Web.Controllers;

[Route("train")]
public class TrainController(
    SessionService sessions,
    TemplateService templates,
    ExerciseService exercises,
    TrainingAnalytics analytics,
    ExerciseSettingsService settings,
    ProfileService profiles,
    Localizer localizer) : Controller
{
    [HttpGet("")]
    public async Task<IActionResult> Index(CancellationToken ct) =>
        View(new TrainViewModel(await sessions.GetActiveAsync(ct), await templates.ListAsync(ct), await profiles.GetAsync(ct)));

    [HttpGet("plans")]
    public async Task<IActionResult> Plans(CancellationToken ct)
    {
        var profile = await profiles.GetAsync(ct);
        var today = await profiles.TodayAsync(ct);
        var recommended = StarterPlans.Recommend(profile.BirthYear, today.Year);
        return View(new StarterPlansViewModel(StarterPlans.All, recommended.Id));
    }

    [HttpPost("plans")]
    public async Task<IActionResult> ApplyPlan(string planId, CancellationToken ct)
    {
        var plan = StarterPlans.Find(planId) ?? throw new NotFoundException("Starting plan not found.");
        await templates.CreateFromStarterPlanAsync(plan.Id, name => localizer[name], ct);
        TempData.Notice(new LocalText("Added {0}.", localizer[plan.Name]));
        return Redirect("/train");
    }

    [HttpPost("start")]
    public async Task<IActionResult> Start(int? templateId, CancellationToken ct)
    {
        var session = await sessions.StartAsync(templateId, ct);
        return Redirect($"/train/sessions/{session.Id}");
    }

    [HttpGet("history")]
    public async Task<IActionResult> History(int page, CancellationToken ct) =>
        View(await sessions.HistoryAsync(page, ct));

    [HttpGet("sessions/{id:int}")]
    public async Task<IActionResult> Session(int id, CancellationToken ct)
    {
        var session = await sessions.GetAsync(id, ct);
        var guidance = await analytics.GuidanceAsync(session, ct);
        var profile = await profiles.GetAsync(ct);
        return View(new SessionViewModel(
            session,
            guidance.Suggestions,
            await settings.ForAsync(session.Exercises.Select(e => e.ExerciseId), ct),
            profile.BarWeightKg,
            guidance.LastTime,
            session.IsActive ? await sessions.LastTemplateNoteAsync(session, ct) : null,
            profile.RestAlerts,
            profile.TrackRpe,
            profile.HiddenFeatures.Enabled(HiddenFeatures.WarmupRamp) ? profile.PlatesKg : null));
    }

    [HttpGet("sessions/{id:int}/summary")]
    public async Task<IActionResult> Summary(int id, CancellationToken ct)
    {
        var summary = await sessions.SummaryAsync(id, ct);
        return View(new SummaryViewModel(summary, await analytics.RecordsAsync(summary.Session, ct), await analytics.FirstTimesAsync(summary.Session, ct)));
    }

    [HttpPost("sessions/{id:int}/finish")]
    public async Task<IActionResult> Finish(int id, CancellationToken ct)
    {
        await sessions.FinishAsync(id, ct);
        return Redirect($"/train/sessions/{id}/summary");
    }

    [HttpPost("sessions/{id:int}/notes")]
    public async Task<IActionResult> Notes(int id, string? notes, CancellationToken ct)
    {
        await sessions.SetNotesAsync(id, notes, ct);
        return Redirect($"/train/sessions/{id}");
    }

    [HttpPost("sessions/{id:int}/delete")]
    public async Task<IActionResult> Delete(int id, int page, CancellationToken ct)
    {
        await sessions.DeleteAsync(id, ct);
        TempData.Notice("Workout deleted.");
        return Redirect(page > 1 ? $"/train/history?page={page}" : "/train/history");
    }

    [HttpGet("sessions/{id:int}/add-exercise")]
    public async Task<IActionResult> AddExercise(int id, CancellationToken ct)
    {
        var session = await sessions.GetAsync(id, ct);
        return View("ExercisePicker", new ExercisePickerViewModel(
            "Add exercise", $"/train/sessions/{id}/exercises", $"/train/sessions/{id}", await exercises.ListAsync(ct),
            Multi: true, AlreadyIn: session.Exercises.Select(e => e.ExerciseId).ToHashSet(), AddTo: $"session:{id}"));
    }

    /// <summary>Adds the picked exercises in the order they were picked.</summary>
    [HttpPost("sessions/{id:int}/exercises")]
    public async Task<IActionResult> AddExercise(int id, List<int>? exerciseIds, CancellationToken ct)
    {
        var (first, duplicate) = await sessions.AddExercisesAsync(id, exerciseIds ?? [], ct);
        if (duplicate is not null)
        {
            TempData.Notice(new LocalText("Added a second {0}.", localizer.Exercise(duplicate)));
        }

        if (first is { } f)
        {
            TempData.Focus($"ex-{f}");
        }

        return Redirect($"/train/sessions/{id}");
    }

    [HttpGet("sessions/{id:int}/reorder")]
    public async Task<IActionResult> Reorder(int id, CancellationToken ct)
    {
        var session = await sessions.GetAsync(id, ct);
        return View("Reorder", new ReorderViewModel($"/train/sessions/{id}/order", $"/train/sessions/{id}",
            session.Exercises.Select(e => (e.Id, localizer.Exercise(e.Exercise))).ToList()));
    }

    [HttpPost("sessions/{id:int}/order")]
    public async Task<IActionResult> Order(int id, List<int> ids, CancellationToken ct)
    {
        await sessions.ReorderAsync(id, ids, ct);
        return Redirect($"/train/sessions/{id}");
    }

    [HttpGet("session-exercises/{id:int}/swap")]
    public async Task<IActionResult> Swap(int id, CancellationToken ct)
    {
        var item = await sessions.GetExerciseAsync(id, ct);
        return View("ExercisePicker", new ExercisePickerViewModel(
            new LocalText("Swap {0}", localizer.Exercise(item.Exercise)),
            $"/train/session-exercises/{id}/swap",
            $"/train/sessions/{item.SessionId}",
            ExerciseOrder.ForSwap(await exercises.ListAsync(ct), item.Exercise),
            CurrentId: item.ExerciseId));
    }

    [HttpPost("session-exercises/{id:int}/swap")]
    public async Task<IActionResult> Swap(int id, int exerciseId, CancellationToken ct)
    {
        var (sessionId, slot) = await sessions.SwapExerciseAsync(id, exerciseId, ct);
        TempData.Focus($"ex-{slot}");
        return Redirect($"/train/sessions/{sessionId}");
    }

    [HttpPost("session-exercises/{id:int}/move")]
    public async Task<IActionResult> MoveExercise(int id, int direction, CancellationToken ct)
    {
        var sessionId = await sessions.MoveExerciseAsync(id, direction, ct);
        TempData.Focus($"ex-{id}");
        return Redirect($"/train/sessions/{sessionId}");
    }

    [HttpPost("session-exercises/{id:int}/link-next")]
    public async Task<IActionResult> LinkWithNext(int id, CancellationToken ct)
    {
        var sessionId = await sessions.LinkWithNextAsync(id, ct);
        TempData.Focus($"ex-{id}");
        return Redirect($"/train/sessions/{sessionId}");
    }

    [HttpPost("session-exercises/{id:int}/unlink")]
    public async Task<IActionResult> Unlink(int id, CancellationToken ct)
    {
        var sessionId = await sessions.UnlinkAsync(id, ct);
        TempData.Focus($"ex-{id}");
        return Redirect($"/train/sessions/{sessionId}");
    }

    [HttpPost("session-exercises/{id:int}/remove")]
    public async Task<IActionResult> RemoveExercise(int id, CancellationToken ct)
    {
        var sessionId = await sessions.RemoveExerciseAsync(id, ct);
        TempData.Undo("Exercise removed.", $"/undo/session-exercise/{id}");
        return Redirect($"/train/sessions/{sessionId}");
    }

    /// <summary>
    /// The plate calculator sheet. Opened from the card it starts from the last working set, else the suggestion;
    /// once the sheet's own field sends (typed), only what is in the field counts, so clearing it asks for a weight.
    /// </summary>
    [HttpGet("session-exercises/{id:int}/plates")]
    [HandlesInvalidNumbers]
    public async Task<IActionResult> Plates(int id, decimal? weight, decimal? suggested, bool typed, CancellationToken ct)
    {
        var exercise = await sessions.GetExerciseAsync(id, ct);
        var profile = await profiles.GetAsync(ct);
        var bar = PlateMath.BarFor(exercise.Exercise.Equipment, (await settings.GetAsync(exercise.ExerciseId, ct))?.BarWeightKg, profile.BarWeightKg)
            ?? throw new NotFoundException();
        var target = typed ? weight : weight ?? await sessions.LastWorkingWeightAsync(id, ct) ?? suggested;
        var load = target is > 0 and <= SetRules.MaxWeightKg ? PlateMath.PerSide(target.Value, bar, profile.PlatesKg) : null;
        var ramp = load is { BelowBar: false } && WarmupRamp.Leads(exercise) && profile.HiddenFeatures.Enabled(HiddenFeatures.WarmupRamp)
            ? WarmupRamp.For(target!.Value, bar, profile.PlatesKg, exercise.WeightIncrementKg) : [];
        return PartialView("_Plates", new PlatesViewModel(id, bar, target, load, ramp.Select(r => (r, PlateMath.PerSide(r.WeightKg, bar, profile.PlatesKg))).ToList()));
    }

    /// <summary>
    /// Adds an empty row for an extra working set or a warmup, stored on the session exercise; htmx appends it. The first
    /// warm-up brings the whole ramp when the working weight is known (SPEC 5.16).
    /// </summary>
    [HttpPost("session-exercises/{id:int}/slots")]
    public async Task<IActionResult> AddSlot(int id, bool warmup, CancellationToken ct)
    {
        if (warmup)
        {
            var ramp = await RampAsync(id, ct);
            var (warmed, added) = await sessions.AddSlotAsync(id, true, ct, ramp.Count);
            return PartialView("_SetRows", SetRowViewModel.BlankWarmups(warmed, ramp).TakeLast(added).ToList());
        }

        // An extra working set starts from the last one logged.
        var (exercise, _) = await sessions.AddSlotAsync(id, false, ct);
        var last = exercise.Sets.Where(s => !s.IsWarmup).MaxBy(s => s.SetNumber);
        var target = last is null ? null : new Plate.Core.Training.SetTarget(last.WeightKg, last.Amount);
        return PartialView("_SetRow", SetRowViewModel.Blank(id, false, target, exercise.IsTimed, exercise.IsUnilateral) with { Carried = target is not null, CarriedRight = last?.RepsRight });
    }

    /// <summary>The same ramp the session page draws for this exercise.</summary>
    private async Task<IReadOnlyList<SetTarget>> RampAsync(int id, CancellationToken ct)
    {
        var profile = await profiles.GetAsync(ct);
        if (!profile.HiddenFeatures.Enabled(HiddenFeatures.WarmupRamp)) return [];
        var (exercise, _, _, suggestion) = await analytics.SuggestionInputsAsync(id, ct);
        if (!exercise.Session.IsActive) return [];
        var bar = PlateMath.BarFor(exercise.Exercise.Equipment, (await settings.GetAsync(exercise.ExerciseId, ct))?.BarWeightKg, profile.BarWeightKg);
        return WarmupRamp.For(exercise, suggestion, bar, profile.PlatesKg);
    }

    /// <summary>Removes an empty row (swiped away). An empty response takes the row off the page; 400 when it can't go.</summary>
    [HttpPost("session-exercises/{id:int}/slots/remove")]
    public async Task<IActionResult> RemoveSlot(int id, bool warmup, int? rung, CancellationToken ct) =>
        await sessions.RemoveSlotAsync(id, warmup, ct, rung)
            ? Content("")
            : throw new ValidationException(warmup ? "There is no empty warm-up row to remove." : "An exercise keeps at least one set.");

    [HttpPost("sets")]
    public async Task<IActionResult> LogSet(LogSetForm form, CancellationToken ct)
    {
        if (!ModelState.IsValid) throw new ValidationException("Enter a valid number.");
        var set = await sessions.LogSetAsync(
            new LogSetInput(form.ClientId, form.SessionExerciseId, form.WeightKg ?? 0, form.Reps ?? 0, form.Rpe, form.IsWarmup, form.CompletedAt, form.RepsRight),
            ct);
        return PartialView("_SetRow", SetRowViewModel.AfterLog(set));
    }

    /// <summary>Several queued sets in one request, in the order they were done. Each stands on its own: one refused doesn't stop the rest.</summary>
    [HttpPost("sets/batch")]
    public async Task<IActionResult> LogSets([FromForm] List<LogSetForm>? sets, CancellationToken ct)
    {
        if (sets is null || sets.Count is 0 or > 50)
        {
            return BadRequest();
        }

        var rows = new List<SetBatchRowViewModel>(sets.Count);
        for (int i = 0; i < sets.Count; i++)
        {
            var form = sets[i];
            try
            {
                if (ModelState.GetFieldValidationState($"sets[{i}]") == ModelValidationState.Invalid)
                    throw new ValidationException("Enter a valid number.");
                var set = await sessions.LogSetAsync(
                    new LogSetInput(form.ClientId, form.SessionExerciseId, form.WeightKg ?? 0, form.Reps ?? 0, form.Rpe, form.IsWarmup, form.CompletedAt, form.RepsRight),
                    ct);
                rows.Add(new SetBatchRowViewModel(form.ClientId, 200, SetRowViewModel.AfterLog(set), null));
            }
            catch (ValidationException ex)
            {
                rows.Add(new SetBatchRowViewModel(form.ClientId, 400, null, localizer[ex.Text]));
            }
            catch (NotFoundException)
            {
                rows.Add(new SetBatchRowViewModel(form.ClientId, 404, null, null));
            }
        }

        return PartialView("_SetRowsBatch", rows);
    }

    [HttpPost("sets/{id:int}/update")]
    public async Task<IActionResult> UpdateSet(int id, decimal? weightKg, int? reps, int? repsRight, decimal? rpe, CancellationToken ct)
    {
        if (!ModelState.IsValid) throw new ValidationException("Enter a valid number.");
        if (weightKg is null || reps is null)
        {
            throw new ValidationException("Fill in both numbers of the set.");
        }

        await sessions.UpdateSetAsync(id, weightKg.Value, reps.Value, rpe, ct, repsRight, Request.Form.ContainsKey("rpe"));
        return NoContent();
    }

    [HttpPost("sets/{id:int}/delete")]
    public async Task<IActionResult> DeleteSet(int id, CancellationToken ct)
    {
        var set = await sessions.DeleteSetAsync(id, ct);

        // htmx turns this header into a "gym:undo" event; motion.js shows the toast. The text is a script string (t()).
        Response.Headers["HX-Trigger"] = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["gym:undo"] = new { text = "Set deleted.", url = $"/undo/set/{id}" },
        });
        return PartialView("_SetRow", SetRowViewModel.Blank(set.SessionExerciseId, set.IsWarmup, timed: set.Seconds is not null, unilateral: set.SessionExercise.IsUnilateral));
    }

    public record LogSetForm(Guid ClientId, int SessionExerciseId, decimal? WeightKg, int? Reps, decimal? Rpe, bool IsWarmup, DateTimeOffset? CompletedAt, int? RepsRight);
}
