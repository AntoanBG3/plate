using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Plate.Core.Domain;
using Plate.Web.Features;
using Plate.Web.Features.Admin;
using Plate.Web.Features.Localization;
using Plate.Web.Features.Training;
using Plate.Web.ViewModels;

namespace Plate.Web.Controllers;

/// <summary>The admin area's exercises: the library everyone has (SPEC 14.14).</summary>
[Route("admin/exercises")]
[Authorize(Policy = AdminPolicy.Name)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class AdminExercisesController(SharedExercises exercises, ExercisePhotos photos) : Controller
{
    private const string ListUrl = "/admin/exercises";

    [HttpGet("")]
    public async Task<IActionResult> Index(CancellationToken ct) => View(await exercises.ListAsync(ct));

    [HttpGet("new")]
    public IActionResult New() => View("Edit", new SharedExerciseViewModel(new Exercise { Equipment = Equipment.Barbell }, false, null));

    [HttpPost("")]
    [EnableRateLimiting(RateLimits.Admin)]
    [RequestSizeLimit(2 * 1024 * 1024)]
    public async Task<IActionResult> Create(ExerciseForm form, SettingsExercisesController.InfoForm info, CancellationToken ct)
    {
        CheckForm();
        var photo = await info.PhotoBytesAsync(ct);
        var exercise = await exercises.AddAsync(form.ToInput(info), ct);
        if (photo is not null)
        {
            await photos.SetAsync(exercise.Id, photo, ct, shared: true);
        }

        TempData.Notice("Exercise saved.");
        return Redirect(ListUrl);
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Edit(int id, CancellationToken ct) =>
        View(new SharedExerciseViewModel(await exercises.GetAsync(id, ct), await exercises.IsUsedAsync(id, ct), await photos.UrlAsync(id, ct)));

    [HttpPost("{id:int}")]
    [EnableRateLimiting(RateLimits.Admin)]
    [RequestSizeLimit(2 * 1024 * 1024)]
    public async Task<IActionResult> Update(int id, ExerciseForm form, SettingsExercisesController.InfoForm info, CancellationToken ct)
    {
        CheckForm();
        var photo = await info.PhotoBytesAsync(ct);
        await exercises.UpdateAsync(id, form.ToInput(info), ct);
        if (photo is not null)
        {
            await photos.SetAsync(id, photo, ct, shared: true);
        }
        else if (info.RemovePhoto)
        {
            await photos.RemoveAsync(id, ct, shared: true);
        }

        TempData.Notice("Exercise saved.");
        return Redirect(ListUrl);
    }

    [HttpPost("{id:int}/archive")]
    [EnableRateLimiting(RateLimits.Admin)]
    public async Task<IActionResult> Archive(int id, bool archived, CancellationToken ct)
    {
        await exercises.ArchiveAsync(id, archived, ct);
        TempData.Notice(archived ? "Exercise archived." : "Exercise restored.");
        return Redirect(ListUrl);
    }

    [HttpPost("{id:int}/delete")]
    [EnableRateLimiting(RateLimits.Admin)]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        await exercises.DeleteAsync(id, ct);
        TempData.Notice("Exercise deleted.");
        return Redirect(ListUrl);
    }

    /// <summary>The fields a user's own exercise has as well, and the Bulgarian ones.</summary>
    public record ExerciseForm(string? Name, string? NameBg, string? DescriptionBg, Muscle PrimaryMuscle, Equipment Equipment, List<Muscle>? SecondaryMuscles)
    {
        public SharedExerciseInput ToInput(SettingsExercisesController.InfoForm info) =>
            new(Name, NameBg, DescriptionBg, PrimaryMuscle, Equipment, SecondaryMuscles ?? [], info.ToInfo());
    }

    /// <summary>A muscle or equipment this version doesn't know must not be read as the first one in the list.</summary>
    private void CheckForm()
    {
        if (!ModelState.IsValid)
        {
            throw new ValidationException("Choose a valid muscle and equipment.");
        }
    }
}
