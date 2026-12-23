using Plate.Core.Domain;
using Plate.Web.Features.Menu;
using Microsoft.AspNetCore.Mvc;

namespace Plate.Web.Controllers;

/// <summary>A sample menu for the day (SPEC 14.9).</summary>
[Route("food/menu")]
public class MenuController(MenuService menus) : Controller
{
    /// <param name="number">Another number is another menu; without one it is today's.</param>
    /// <param name="without">The categories left out.</param>
    [HttpGet("")]
    public async Task<IActionResult> Index(int? number, FoodCategory[] without, CancellationToken ct) => View(await menus.GetAsync(number, without, ct));
}
