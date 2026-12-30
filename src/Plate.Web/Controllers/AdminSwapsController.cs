using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Plate.Web.Features;
using Plate.Web.Features.Admin;
using Plate.Web.ViewModels;

namespace Plate.Web.Controllers;

/// <summary>Suggested foods that were saved as another one, the most frequent mistake first (SPEC 12, Food).</summary>
[Route("admin/swaps")]
[Authorize(Policy = AdminPolicy.Name)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class AdminSwapsController(SwapAdmin swaps, FoodAdmin foods) : Controller
{
    [HttpGet("")]
    public async Task<IActionResult> List(CancellationToken ct) => View(await swaps.ListAsync(ct));

    /// <param name="suggested">The food that was suggested; 0 when there was no match.</param>
    /// <param name="saved">The food it was saved as; 0 for values of the user's own.</param>
    [HttpGet("{suggested:int}/{saved:int}")]
    public async Task<IActionResult> Pair(int suggested, int saved, CancellationToken ct)
    {
        var all = await swaps.ListAsync(ct);
        var pair = all.Find(p => (p.Suggested.Id ?? 0) == suggested && (p.Saved.Id ?? 0) == saved) ?? throw new NotFoundException();
        ViewData["List"] = new AdminList("_Swaps", all, AdminSwap.Key(pair));
        return View(new AdminSwap(pair, await swaps.PeopleAsync(pair, ct), await foods.PagesAsync(new[] { pair.Suggested.Id, pair.Saved.Id }.OfType<int>(), ct)));
    }
}
