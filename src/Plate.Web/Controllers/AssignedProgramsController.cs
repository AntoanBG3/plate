using Plate.Web.Features.Localization;
using Plate.Web.Features.Programs;
using Microsoft.AspNetCore.Mvc;

namespace Plate.Web.Controllers;

/// <summary>A program a trainer assigned to the signed-in user: what is in it, accept and decline (SPEC 14.1).</summary>
[Route("train/assigned")]
public class AssignedProgramsController(AssignedPrograms programs) : Controller
{
    /// <summary>What is in the program, and how much of it is done once it is accepted.</summary>
    [HttpGet("{id:int}")]
    public async Task<IActionResult> Show(int id, CancellationToken ct) => View(await programs.GetAsync(id, ct));

    /// <summary>Copies the workouts to the user's own templates.</summary>
    [HttpPost("{id:int}/accept")]
    public async Task<IActionResult> Accept(int id, CancellationToken ct)
    {
        await programs.AcceptAsync(id, ct);
        TempData.Notice("Program accepted. Its workouts are at the end of your templates.");
        return Redirect("/train");
    }

    /// <summary>The page is on the screen with this comment as the newest, so it and the older ones are read.</summary>
    [HttpPost("{id:int}/seen")]
    public async Task<IActionResult> Seen(int id, int commentId, CancellationToken ct)
    {
        await programs.SeenAsync(id, commentId, ct);
        return NoContent();
    }

    /// <summary>Turns the program down; it leaves the user's lists.</summary>
    [HttpPost("{id:int}/decline")]
    public async Task<IActionResult> Decline(int id, CancellationToken ct)
    {
        await programs.DeclineAsync(id, ct);
        TempData.Notice("Program declined.");
        return Redirect("/train");
    }
}
