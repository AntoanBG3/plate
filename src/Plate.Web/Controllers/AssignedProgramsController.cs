using Plate.Web.Features.Localization;
using Plate.Web.Features.Programs;
using Microsoft.AspNetCore.Mvc;

namespace Plate.Web.Controllers;

/// <summary>A program a trainer assigned to the signed-in user: what is in it, accept and decline (SPEC 14.1).</summary>
[Route("train/assigned")]
public class AssignedProgramsController(AssignedPrograms programs) : Controller
{
    [HttpGet("{id:int}")]
    public async Task<IActionResult> Show(int id, CancellationToken ct) => View(await programs.GetAsync(id, ct));

    [HttpPost("{id:int}/accept")]
    public async Task<IActionResult> Accept(int id, CancellationToken ct)
    {
        await programs.AcceptAsync(id, ct);
        TempData.Notice("Program accepted. Its workouts are at the end of your templates.");
        return Redirect("/train");
    }

    [HttpPost("{id:int}/decline")]
    public async Task<IActionResult> Decline(int id, CancellationToken ct)
    {
        await programs.DeclineAsync(id, ct);
        TempData.Notice("Program declined.");
        return Redirect("/train");
    }
}
