using Microsoft.AspNetCore.Mvc;
using Plate.Core.Domain;
using Plate.Web.Features;
using Plate.Web.Features.Food;
using Plate.Web.Features.Localization;
using Plate.Web.ViewModels;

namespace Plate.Web.Controllers;

/// <summary>Your foods in Settings (SPEC 7, Your foods): the foods this account typed in by hand, the ones it shares included.</summary>
[Route("settings/foods")]
public class OwnFoodsController(OwnFoodService ownFoods) : Controller
{
    private const string ListUrl = "/settings/foods";

    /// <summary>The food just deleted, which the list's script takes out of the foods picked on the Search tab.</summary>
    public const string DeletedKey = "DeletedFood";

    [HttpGet("")]
    public async Task<IActionResult> Index(CancellationToken ct) => View(await ownFoods.ListAsync(ct));

    /// <param name="from">A shared food to fill the form in from; the account's own food with its barcode opens instead.</param>
    [HttpGet("new")]
    public async Task<IActionResult> New(int? from, CancellationToken ct)
    {
        if (from is not { } id)
        {
            return View("Edit", new OwnFoodViewModel(null, new OwnFoodInput(null, null, null, FoodUnit.Grams, null, null, null, null, null, null, null)));
        }

        var (food, own) = await ownFoods.ToCopyAsync(id, ct);
        return own is null
            ? View("Edit", new OwnFoodViewModel(null, OwnFoodInput.From(food) with { Name = food.DisplayName() }, CopyOf: id))
            : Redirect($"{ListUrl}/{own.Id}");
    }

    /// <summary>Saves a new food without logging it.</summary>
    [HttpPost("")]
    public async Task<IActionResult> Create(OwnFoodInput input, int? from, CancellationToken ct)
    {
        CheckForm();
        await ownFoods.AddAsync(input, ct, copyOf: from);
        TempData.Notice("Food saved.");
        return Redirect(ListUrl);
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Edit(int id, CancellationToken ct)
    {
        var food = await ownFoods.GetAsync(id, ct);
        return View(new OwnFoodViewModel(id, OwnFoodInput.From(food), Shared: food.OwnerUserId is null));
    }

    /// <summary>Saves the changes, for everyone when the food is shared; what is already logged stays as it was.</summary>
    [HttpPost("{id:int}")]
    public async Task<IActionResult> Update(int id, OwnFoodInput input, CancellationToken ct)
    {
        CheckForm();
        await ownFoods.UpdateAsync(id, input, ct);
        TempData.Notice("Food saved.");
        return Redirect(ListUrl);
    }

    /// <summary>Deletes a private food; what is already logged stays.</summary>
    [HttpPost("{id:int}/delete")]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        await ownFoods.DeleteAsync(id, ct);
        TempData.Notice("Food deleted.");
        TempData[DeletedKey] = id;
        return Redirect(ListUrl);
    }

    /// <summary>Keeps a food this account shared for itself; what others have logged stays.</summary>
    [HttpPost("{id:int}/stop-sharing")]
    public async Task<IActionResult> StopSharing(int id, CancellationToken ct)
    {
        await ownFoods.StopSharingAsync(id, ct);
        TempData.Notice("Only you see this food now.");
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
