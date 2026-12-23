using Plate.Web.Features.Analysis;
using Microsoft.AspNetCore.Mvc;

namespace Plate.Web.Controllers;

/// <summary>Statistics and charts for a period the signed-in user chooses (SPEC 14.10).</summary>
[Route("progress/report")]
public class ReportController(ReportService reports) : Controller
{
    /// <param name="from">The first day; four weeks before the last one when left out.</param>
    /// <param name="to">The last day; today when left out or in the future.</param>
    [HttpGet("")]
    public async Task<IActionResult> Index(DateOnly? from, DateOnly? to, CancellationToken ct) => View(await reports.GetAsync(from, to, ct));
}
