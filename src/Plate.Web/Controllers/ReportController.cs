using Plate.Web.Features.Analysis;
using Microsoft.AspNetCore.Mvc;

namespace Plate.Web.Controllers;

/// <summary>Statistics and charts for a period the signed-in user chooses (SPEC 5.14).</summary>
[Route("progress/report")]
public class ReportController(ReportService reports) : Controller
{
    [HttpGet("")]
    public async Task<IActionResult> Index([FromQuery] ReportQuery query, CancellationToken ct) => View(await reports.GetAsync(query, ct));
}
