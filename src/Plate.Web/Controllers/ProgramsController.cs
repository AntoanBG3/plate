using System.Text.Json;
using Plate.Core.Text;
using Plate.Web.Features;
using Plate.Web.Features.Admin;
using Plate.Web.Features.Localization;
using Plate.Web.Features.Programs;
using Plate.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Plate.Web.Controllers;

/// <summary>A trainer's own programs (SPEC 14.1). Every action needs the trainer role; without it the pages are a 404.</summary>
[Route("train/programs")]
[Authorize(Roles = AppRoles.Trainer)]
public class ProgramsController(TrainerPrograms programs) : Controller
{
    /// <summary>The trainer's programs.</summary>
    [HttpGet("")]
    public async Task<IActionResult> Index(CancellationToken ct) => View(await programs.ListAsync(ct));

    /// <summary>Makes an empty program and opens it.</summary>
    [HttpPost("")]
    public async Task<IActionResult> Create(string name, CancellationToken ct)
    {
        var program = await programs.CreateAsync(name, ct);
        return Redirect($"/train/programs/{program.Id}");
    }

    /// <summary>A program with its workouts and the people it is assigned to.</summary>
    [HttpGet("{id:int}")]
    public async Task<IActionResult> Edit(int id, CancellationToken ct) =>
        View(new ProgramEditViewModel(await programs.GetAsync(id, ct), await programs.PeopleAsync(id, ct), await programs.CommentsAsync(id, ct)));

    /// <summary>The name and description save themselves as they change (data-autosave), like the template editor.</summary>
    [HttpPost("{id:int}")]
    public async Task<IActionResult> Update(int id, string name, string? description, CancellationToken ct)
    {
        var program = await programs.UpdateAsync(id, name, description, ct);
        if (!Request.Headers.ContainsKey("HX-Request"))
        {
            return Redirect($"/train/programs/{id}");
        }

        // The titles on the page follow the saved name (site.js), as in the template editor.
        Response.Headers["HX-Trigger"] = JsonSerializer.Serialize(new Dictionary<string, object> { ["gym:renamed"] = new { name = program.Name } });
        return NoContent();
    }

    /// <summary>Deletes the program; people who accepted it keep their copies.</summary>
    [HttpPost("{id:int}/delete")]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        await programs.DeleteAsync(id, ct);
        TempData.Notice("Program deleted.");
        return Redirect("/train/programs");
    }

    /// <summary>Adds a workout and opens it in the template editor.</summary>
    [HttpPost("{id:int}/workouts")]
    public async Task<IActionResult> AddWorkout(int id, string name, CancellationToken ct)
    {
        var workout = await programs.AddWorkoutAsync(id, name, ct);
        return Redirect($"/train/templates/{workout.Id}");
    }

    /// <summary>Assigns the program to an account by its email.</summary>
    [HttpPost("{id:int}/people")]
    [EnableRateLimiting(RateLimits.Assign)]
    public async Task<IActionResult> Assign(int id, string? email, CancellationToken ct)
    {
        var assigned = await programs.AssignAsync(id, email, ct);
        TempData.Notice(new LocalText("Assigned to {0}. They will see it on Today.", assigned));
        return Redirect($"/train/programs/{id}");
    }

    /// <summary>Takes the assignment back.</summary>
    [HttpPost("{id:int}/people/{assignmentId:int}/remove")]
    public async Task<IActionResult> RemovePerson(int id, int assignmentId, CancellationToken ct)
    {
        await programs.RemovePersonAsync(id, assignmentId, ct);
        return Redirect($"/train/programs/{id}");
    }

    /// <summary>Comments on the program for everyone who has it, or for one person.</summary>
    [HttpPost("{id:int}/comments")]
    public async Task<IActionResult> Comment(int id, string? text, int? assignmentId, CancellationToken ct)
    {
        await programs.CommentAsync(id, text, assignmentId, ct);
        TempData.Notice("Comment added.");
        return Redirect($"/train/programs/{id}");
    }

    [HttpPost("{id:int}/comments/{commentId:int}/delete")]
    public async Task<IActionResult> DeleteComment(int id, int commentId, CancellationToken ct)
    {
        await programs.DeleteCommentAsync(id, commentId, ct);
        return Redirect($"/train/programs/{id}");
    }
}
