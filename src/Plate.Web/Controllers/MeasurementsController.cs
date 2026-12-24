using Plate.Web.Features.Body;
using Plate.Web.Features.Localization;
using Plate.Web.Features.Profile;
using Plate.Web.ViewModels;
using Microsoft.AspNetCore.Mvc;

namespace Plate.Web.Controllers;

/// <summary>The signed-in user's measurements: the history, and adding, changing and deleting one (SPEC 7, Measurements).</summary>
[Route("progress/measurements")]
public class MeasurementsController(MeasurementService measurements, BodyweightService bodyweights, ProfileService profiles) : Controller
{
    /// <param name="before">Shows the measurements before this day, for the "Older" link.</param>
    [HttpGet("")]
    public async Task<IActionResult> Index(DateOnly? before, CancellationToken ct) => View(await measurements.ListAsync(before, ct));

    /// <summary>When today is already measured, the form starts at the last day that isn't and links to today's measurement.</summary>
    [HttpGet("new")]
    public async Task<IActionResult> New(CancellationToken ct)
    {
        var today = await profiles.TodayAsync(ct);
        return View("Edit", new MeasurementViewModel(null, await measurements.FreeDayAsync(ct), null, null, today, await bodyweights.GetForDayAsync(today, ct)));
    }

    /// <summary>Saves a new measurement; a day that already has one is refused.</summary>
    [HttpPost("")]
    public async Task<IActionResult> Create(DateOnly? date, decimal? weightKg, decimal? waistCm, CancellationToken ct)
    {
        await measurements.AddAsync(new MeasurementInput(date, weightKg, waistCm), ct);
        TempData.Notice("Measurement saved.");
        return Redirect("/progress/measurements");
    }

    /// <summary>The form with a measurement of the user.</summary>
    [HttpGet("{id:int}")]
    public async Task<IActionResult> Edit(int id, CancellationToken ct)
    {
        var m = await measurements.GetAsync(id, ct);
        return View(new MeasurementViewModel(m.Id, m.Date, m.WeightKg, m.WaistCm, await profiles.TodayAsync(ct)));
    }

    /// <summary>Saves the changed day, weight or waist.</summary>
    [HttpPost("{id:int}")]
    public async Task<IActionResult> Update(int id, DateOnly? date, decimal? weightKg, decimal? waistCm, CancellationToken ct)
    {
        await measurements.UpdateAsync(id, new MeasurementInput(date, weightKg, waistCm), ct);
        TempData.Notice("Measurement saved.");
        return Redirect("/progress/measurements");
    }

    /// <summary>Deletes the measurement.</summary>
    [HttpPost("{id:int}/delete")]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        await measurements.DeleteAsync(id, ct);
        TempData.Notice("Measurement deleted.");
        return Redirect("/progress/measurements");
    }
}
