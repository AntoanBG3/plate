using Plate.Web.Features;
using Plate.Web.Features.Admin;
using Plate.Web.Features.Feedback;
using Plate.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Plate.Web.Controllers;

/// <summary>Label scans in the admin area: the photo beside what the model read and what was saved (SPEC 12).</summary>
[Route("admin/labels")]
[Authorize(Policy = AdminPolicy.Name)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class AdminLabelsController(LabelScanReport labels, FoodAdmin foods, TimeProvider time) : Controller
{
    [HttpGet("")]
    public async Task<IActionResult> List(string? since, CancellationToken ct, LabelScanFilter show = LabelScanFilter.Problems) => View(await ScansAsync(since, show, ct));

    private async Task<AdminLabelList> ScansAsync(string? since, LabelScanFilter show, CancellationToken ct)
    {
        since ??= AdminLabelList.DefaultSince;
        return new AdminLabelList(since, show, await labels.ListAsync(Since(since), show, AdminLabelList.Most, ct));
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Scan(int id, string? since, CancellationToken ct, LabelScanFilter show = LabelScanFilter.Problems)
    {
        var scan = await labels.GetAsync(id, ct) ?? throw new NotFoundException();
        ViewData["List"] = new AdminList("_Labels", await ScansAsync(since, show, ct), $"{id}");
        return View(new AdminLabelScan(scan, AdminUnlock.Current(HttpContext)?.IsConfirmed(time.GetUtcNow()) == true,
            scan.FoodItemId is { } food && await foods.HasPageAsync(food, ct) ? food : null));
    }

    /// <summary>The photo, sandboxed like a report's screenshot: it is user content served from the app's own origin.</summary>
    [HttpGet("{id:int}/photo/{number:int=1}")]
    [Authorize(Policy = AdminPolicy.Confirmed)]
    public async Task<IActionResult> Photo(int id, int number, CancellationToken ct)
    {
        var photo = await labels.PhotoAsync(id, number, ct) ?? throw new NotFoundException();
        Response.Headers.ContentSecurityPolicy = "sandbox; default-src 'none'";
        return File(photo.Bytes, photo.ContentType);
    }

    private DateTimeOffset Since(string value) => TimeWindow.SinceOrDefault(value, TimeSpan.FromDays(30), time.GetUtcNow());
}
