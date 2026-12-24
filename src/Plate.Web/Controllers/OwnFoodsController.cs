using Microsoft.AspNetCore.Mvc;
using Plate.Core.Domain;
using Plate.Web.Features;
using Plate.Web.Features.Food;
using Plate.Web.Features.Localization;
using Plate.Web.ViewModels;

namespace Plate.Web.Controllers;

/// <summary>Your foods in Settings (SPEC 7, Your foods): the foods this account typed in by hand.</summary>
[Route("settings/foods")]
public class OwnFoodsController(OwnFoodService ownFoods) : Controller
{
    private const string ListUrl = "/settings/foods";

    /// <summary>The food just deleted, which the list's script takes out of the foods picked on the Search tab.</summary>
    public const string DeletedKey = "DeletedFood";

    /// <summary>A page of the account's own foods. A sort this version doesn't know is by name.</summary>
    [HttpGet("")]
    public async Task<IActionResult> Index(string? q, FoodSort sort, int page, CancellationToken ct) =>
        View(new OwnFoodsViewModel(q?.Trim(), sort, await ownFoods.ListAsync(q, sort, page, ct)));

    /// <summary>An empty form.</summary>
    [HttpGet("new")]
    public IActionResult New() =>
        View("Edit", new OwnFoodViewModel(null, new OwnFoodInput(null, null, null, FoodUnit.Grams, null, null, null, null, null, null, null)));

    /// <summary>Saves a new food without logging it.</summary>
    [HttpPost("")]
    public async Task<IActionResult> Create(OwnFoodInput input, CancellationToken ct)
    {
        CheckForm();
        await ownFoods.AddAsync(input, ct);
        TempData.Notice("Food saved.");
        return Redirect(ListUrl);
    }

    /// <summary>The form with one of the foods.</summary>
    [HttpGet("{id:int}")]
    public async Task<IActionResult> Edit(int id, CancellationToken ct) =>
        View(new OwnFoodViewModel(id, OwnFoodInput.From(await ownFoods.GetAsync(id, ct))));

    /// <summary>Saves the changes; what is already logged stays as it was.</summary>
    [HttpPost("{id:int}")]
    public async Task<IActionResult> Update(int id, OwnFoodInput input, CancellationToken ct)
    {
        CheckForm();
        await ownFoods.UpdateAsync(id, input, ct);
        TempData.Notice("Food saved.");
        return Redirect(ListUrl);
    }

    /// <summary>Deletes the food; what is already logged stays.</summary>
    [HttpPost("{id:int}/delete")]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        await ownFoods.DeleteAsync(id, ct);
        TempData.Notice("Food deleted.");
        TempData[DeletedKey] = id;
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
