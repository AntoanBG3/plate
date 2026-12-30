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
[Route("admin")]
[Authorize(Policy = AdminPolicy.Name)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class AdminFoodsController(FoodAdmin foods) : Controller
{
    private const string ListUrl = "/admin/food";

    [HttpGet("food")]
    public async Task<IActionResult> List(string? q, CancellationToken ct) => View(await FoundAsync(q, ct));

    /// <summary>The list's earlier address.</summary>
    [HttpGet("foods")]
    public IActionResult OldList() => Redirect(ListUrl + Request.QueryString);

    private async Task<AdminFoodList> FoundAsync(string? q, CancellationToken ct) => new(q, await foods.ListAsync(q, ct));

    [HttpGet("foods/{id:int}")]
    public async Task<IActionResult> Food(int id, string? q, CancellationToken ct)
    {
        var food = await foods.GetAsync(id, ct);
        ViewData["List"] = new AdminList("_Foods", await FoundAsync(q, ct), $"{id}");
        return View(food);
    }

    [HttpPost("foods/{id:int}")]
    [EnableRateLimiting(RateLimits.Admin)]
    public async Task<IActionResult> Update(int id, OwnFoodInput input, string? nameBg, string? brand, [FromQuery] string? q, CancellationToken ct)
    {
        // A category or unit this version doesn't know must not be saved as if none was chosen.
        if (!ModelState.IsValid)
        {
            throw new ValidationException("This food form is out of date. Check whether it was saved, then reload before trying again.");
        }

        await foods.UpdateAsync(id, input, nameBg, brand, ct);
        TempData.Notice(new Core.Text.LocalText("Food saved."));
        return Redirect(BackUrl(q));
    }

    [HttpPost("foods/{id:int}/remove")]
    [EnableRateLimiting(RateLimits.Admin)]
    public async Task<IActionResult> Remove(int id, [FromQuery] string? q, CancellationToken ct)
    {
        await foods.RemoveAsync(id, ct);
        TempData.Notice(new Core.Text.LocalText("Food removed."));
        return Redirect(BackUrl(q));
    }

    /// <summary>Where the food was opened from: another opened page, or the list.</summary>
    private string BackUrl(string? q) => AdminReturn.Of(Request)?.Url ?? ListUrl + AdminFoodList.QueryOf(q);
}
