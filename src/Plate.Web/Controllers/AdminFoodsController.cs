using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Plate.Web.Features;
using Plate.Web.Features.Admin;
using Plate.Web.Features.Food;
using Plate.Web.Features.Localization;
using Plate.Web.ViewModels;

namespace Plate.Web.Controllers;

/// <summary>Correcting and removing foods every account uses (SPEC 12, Foods).</summary>
[Route("admin/foods")]
[Authorize(Policy = AdminPolicy.Name)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class AdminFoodsController(FoodAdmin foods) : Controller
{
    [HttpGet("")]
    public async Task<IActionResult> List(string? q, CancellationToken ct) => View(new AdminFoodList(q, await foods.ListAsync(q, ct)));

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Food(int id, CancellationToken ct) => View(await foods.GetAsync(id, ct));

    [HttpPost("{id:int}")]
    [EnableRateLimiting(RateLimits.Admin)]
    public async Task<IActionResult> Update(int id, OwnFoodInput input, string? nameBg, string? brand, CancellationToken ct)
    {
        // A category or unit this version doesn't know must not be saved as if none was chosen.
        if (!ModelState.IsValid)
        {
            throw new ValidationException("This food form is out of date. Check whether it was saved, then reload before trying again.");
        }

        await foods.UpdateAsync(id, input, nameBg, brand, ct);
        TempData.Notice(new Core.Text.LocalText("Food saved."));
        return Redirect("/admin/foods");
    }

    [HttpPost("{id:int}/remove")]
    [EnableRateLimiting(RateLimits.Admin)]
    public async Task<IActionResult> Remove(int id, CancellationToken ct)
    {
        await foods.RemoveAsync(id, ct);
        TempData.Notice(new Core.Text.LocalText("Food removed."));
        return Redirect("/admin/foods");
    }
}
