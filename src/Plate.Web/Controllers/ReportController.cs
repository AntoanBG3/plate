using Plate.Web.Features.Analysis;
using Microsoft.AspNetCore.Mvc;

namespace Plate.Web.Controllers;

/// <summary>Statistics and charts for a period the signed-in user chooses (SPEC 14.10).</summary>
[Route("progress/report")]
public class ReportController(ReportService reports) : Controller
{
    /// <summary>The page, with the statistics and an empty place for each chart.</summary>
    [HttpGet("")]
    public async Task<IActionResult> Index([FromQuery] ReportQuery query, CancellationToken ct) => View(await reports.GetAsync(query, ct));

    /// <summary>What the charts of the same report draw, as JSON. The script on the page asks for it.</summary>
    [HttpGet("data")]
    public async Task<IActionResult> Data([FromQuery] ReportQuery query, CancellationToken ct) => Json(ReportCharts.From(await reports.GetAsync(query, ct)));
}
