using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Plate.Core.Domain;
using Plate.Web.Features;
using Plate.Web.Features.Admin;
using Plate.Web.Features.Food;
using Plate.Web.Features.Localization;
using Plate.Web.ViewModels;

namespace Plate.Web.Controllers;

/// <summary>The admin area's foods: the database everyone searches (SPEC 14.14).</summary>
[Route("admin/foods")]
[Authorize(Policy = AdminPolicy.Name)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class AdminFoodsController(SharedFoods foods) : Controller
{
    private const string ListUrl = "/admin/foods";

    /// <summary>A page of the foods. A filter this version doesn't know is left out.</summary>
    [HttpGet("")]
    public async Task<IActionResult> Index(string? q, FoodCategory? category, FoodSource? source, FoodSort sort, int page, CancellationToken ct)
    {
        var query = new FoodQuery(q?.Trim(), category, source, sort);
        return View(new SharedFoodsViewModel(query, await foods.ListAsync(query, page, ct)));
    }

    [HttpGet("new")]
    public IActionResult New() => View("Edit", new SharedFoodViewModel(null, FoodSource.Manual,
        new SharedFoodInput(null, null, null, null, null, FoodUnit.Grams, null, null, null, null, null, null, null, null, null, false)));

    [HttpPost("")]
    [EnableRateLimiting(RateLimits.Admin)]
    public async Task<IActionResult> Create(SharedFoodInput input, CancellationToken ct)
    {
        CheckForm();
        await foods.AddAsync(input, ct);
        TempData.Notice("Food saved.");
        return Redirect(ListUrl);
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Edit(int id, CancellationToken ct)
    {
        var food = await foods.GetAsync(id, ct);
        return View(new SharedFoodViewModel(id, food.Source, SharedFoodInput.From(food)));
    }

    [HttpPost("{id:int}")]
    [EnableRateLimiting(RateLimits.Admin)]
    public async Task<IActionResult> Update(int id, SharedFoodInput input, CancellationToken ct)
    {
        CheckForm();
        await foods.UpdateAsync(id, input, ct);
        TempData.Notice("Food saved.");
        return Redirect(ListUrl);
    }

    [HttpPost("{id:int}/delete")]
    [EnableRateLimiting(RateLimits.Admin)]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        await foods.DeleteAsync(id, ct);
        TempData.Notice("Food deleted.");
        return Redirect(ListUrl);
    }

    /// <summary>A category or unit this version doesn't know must not be saved as if none was chosen.</summary>
    private void CheckForm()
    {
        if (!ModelState.IsValid)
        {
            throw new ValidationException("This food form is out of date. Check whether it was saved, then reload before trying again.");
        }
    }
}
