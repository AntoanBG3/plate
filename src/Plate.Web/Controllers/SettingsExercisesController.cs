using Plate.Core.Domain;
using Plate.Web.Features;
using Plate.Web.Features.Localization;
using Plate.Web.Features.Training;
using Plate.Web.ViewModels;
using Microsoft.AspNetCore.Mvc;

namespace Plate.Web.Controllers;

/// <summary>The user's custom exercises (SPEC 7 Settings). Creating one from the picker adds it where the picker was.</summary>
[Route("settings/exercises")]
public class SettingsExercisesController(ExerciseService exercises, TemplateService templates, SessionService sessions, ExercisePhotos photos) : Controller
{
    [HttpGet("")]
    public async Task<IActionResult> Index(CancellationToken ct) => View(await exercises.ListOwnAsync(ct));

    /// <param name="addTo">"template:{id}" or "session:{id}" when opened from that picker; the new exercise goes there.</param>
    [HttpGet("new")]
    public IActionResult New(string? name, string? addTo) =>
        View("Edit", new CustomExerciseViewModel(null, name?.Trim() ?? "", Muscle.Chest, Equipment.Barbell, [], AddTo(addTo)));

    [HttpPost("")]
    [RequestSizeLimit(2 * 1024 * 1024)]
    public async Task<IActionResult> Create(string? name, Muscle primaryMuscle, Equipment equipment, List<Muscle>? secondaryMuscles, string? addTo, InfoForm info, CancellationToken ct)
    {
        CheckForm();
        var photo = await info.PhotoBytesAsync(ct);
        var exercise = await exercises.CreateAsync(name ?? "", primaryMuscle, equipment, secondaryMuscles ?? [], info.ToInfo(), ct);
        if (photo is not null)
        {
            await photos.SetAsync(exercise.Id, photo, ct);
        }

        switch (AddTo(addTo))
        {
            case ("template", var id):
                TempData.Focus($"te-{await templates.AddExerciseAsync(id, exercise.Id, ct)}");
                return Redirect($"/train/templates/{id}");
            case ("session", var id):
                TempData.Focus($"ex-{await sessions.AddExerciseAsync(id, exercise.Id, ct)}");
                return Redirect($"/train/sessions/{id}");
            default:
                return Redirect("/settings/exercises");
        }
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Edit(int id, CancellationToken ct)
    {
        var exercise = (await exercises.ListOwnAsync(ct)).FirstOrDefault(e => e.Id == id) ?? throw new NotFoundException();
        return View(new CustomExerciseViewModel(exercise.Id, exercise.Name, exercise.PrimaryMuscle, exercise.Equipment, exercise.SecondaryMuscles, null, await exercises.IsUsedAsync(id, ct),
            new ExerciseInfo(exercise.Category, exercise.Description, exercise.VideoUrl, exercise.Met), await photos.UrlAsync(id, ct)));
    }

    [HttpPost("{id:int}")]
    [RequestSizeLimit(2 * 1024 * 1024)]
    public async Task<IActionResult> Update(int id, string? name, Muscle primaryMuscle, Equipment equipment, List<Muscle>? secondaryMuscles, InfoForm info, CancellationToken ct)
    {
        CheckForm();
        var photo = await info.PhotoBytesAsync(ct);
        await exercises.UpdateAsync(id, name ?? "", primaryMuscle, equipment, secondaryMuscles ?? [], info.ToInfo(), ct);
        if (photo is not null)
        {
            await photos.SetAsync(id, photo, ct);
        }
        else if (info.RemovePhoto)
        {
            await photos.RemoveAsync(id, ct);
        }

        TempData.Notice("Exercise saved.");
        return Redirect("/settings/exercises");
    }

    [HttpPost("{id:int}/delete")]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        await exercises.DeleteAsync(id, ct);
        TempData.Notice("Exercise deleted.");
        return Redirect("/settings/exercises");
    }

    [HttpPost("{id:int}/archive")]
    public async Task<IActionResult> Archive(int id, CancellationToken ct)
    {
        await exercises.ArchiveAsync(id, ct);
        return Redirect("/settings/exercises");
    }

    /// <summary>The catalogue's fields of the form (SPEC 14.12).</summary>
    public record InfoForm(ExerciseCategory Category, string? Description, string? VideoUrl, decimal? Met, IFormFile? Photo, bool RemovePhoto)
    {
        public ExerciseInfo ToInfo() => new(Category, Description, VideoUrl, Met);

        /// <summary>The picked photo, checked before anything is saved; null when none was picked.</summary>
        public async Task<byte[]?> PhotoBytesAsync(CancellationToken ct)
        {
            if (Photo is not { Length: > 0 } file)
            {
                return null;
            }

            using var buffer = new MemoryStream((int)file.Length);
            await file.CopyToAsync(buffer, ct);
            ExercisePhotos.CheckType(buffer.ToArray());
            return buffer.ToArray();
        }
    }

    /// <summary>A muscle or equipment this version doesn't know must not be read as the first one in the list.</summary>
    private void CheckForm()
    {
        if (!ModelState.IsValid)
        {
            throw new ValidationException("Choose a valid muscle and equipment.");
        }
    }

    private static (string Kind, int Id)? AddTo(string? value) =>
        value?.Split(':') is [var kind and ("template" or "session"), var id] && int.TryParse(id, out var n) ? (kind, n) : null;
}
