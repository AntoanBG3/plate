using Plate.Web.Features;
using Plate.Web.Features.Training;
using Plate.Web.ViewModels;
using Microsoft.AspNetCore.Mvc;

namespace Plate.Web.Controllers;

/// <summary>The catalogue of exercises: the shared library and the user's own (SPEC 14.12).</summary>
[Route("train/exercises")]
public class ExerciseCatalogueController(ExerciseService exercises, ExercisePhotos photos) : Controller
{
    [HttpGet("")]
    public async Task<IActionResult> Index(CancellationToken ct) => View(await exercises.ListAsync(ct));

    /// <param name="returnUrl">The workout it was opened from, for Back.</param>
    [HttpGet("{id:int}")]
    public async Task<IActionResult> Show(int id, string? returnUrl, CancellationToken ct)
    {
        var exercise = await exercises.GetAsync(id, ct);
        return View(new ExerciseViewModel(exercise, await photos.UrlAsync(id, ct), Url.IsLocalUrl(returnUrl) ? returnUrl : null));
    }

    /// <summary>The photo itself. Its address changes when it is replaced, so the browser can keep it.</summary>
    [HttpGet("{id:int}/photo")]
    [ResponseCache(Duration = 30 * 24 * 3600, Location = ResponseCacheLocation.Client)]
    public async Task<IActionResult> Photo(int id, CancellationToken ct)
    {
        var photo = await photos.GetAsync(id, ct) ?? throw new NotFoundException();
        return File(photo.Bytes, photo.ContentType);
    }
}
