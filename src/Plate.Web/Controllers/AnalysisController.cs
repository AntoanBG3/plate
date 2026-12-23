using Plate.Web.Features.Analysis;
using Microsoft.AspNetCore.Mvc;

namespace Plate.Web.Controllers;

/// <summary>What the signed-in user's own data says about them (SPEC 14.7).</summary>
[Route("progress/analysis")]
public class AnalysisController(AnalysisService analysis) : Controller
{
    /// <summary>The page with indicators, the forecast and recommendations.</summary>
    [HttpGet("")]
    public async Task<IActionResult> Index(CancellationToken ct) => View(await analysis.GetAsync(ct));
}
