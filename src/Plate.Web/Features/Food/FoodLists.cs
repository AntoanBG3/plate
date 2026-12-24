using Microsoft.EntityFrameworkCore;
using Plate.Core.Domain;
using Plate.Web.Features.Localization;

namespace Plate.Web.Features.Food;

/// <summary>How a list of foods is sorted.</summary>
public enum FoodSort
{
    Name,
    Newest,
    MostEnergy,
    MostProtein,
}

/// <summary>Searching and sorting, the same for the shared foods and for a person's own.</summary>
public static class FoodLists
{
    /// <summary>
    /// The foods with every word of the search in a name or the brand; a number also finds a barcode that starts with it.
    /// </summary>
    public static IQueryable<FoodItem> Matching(this IQueryable<FoodItem> foods, string? search)
    {
        foreach (var word in SearchText.Words(search))
        {
            var (inside, start) = ($"%{word}%", $"{word}%");
            foods = foods.Where(f => EF.Functions.ILike(f.Name, inside, SearchText.Escape) || EF.Functions.ILike(f.NameBg!, inside, SearchText.Escape)
                || EF.Functions.ILike(f.Brand!, inside, SearchText.Escape) || EF.Functions.ILike(f.Barcode!, start, SearchText.Escape));
        }

        return foods;
    }

    /// <summary>In the chosen order; foods that are equal in it stay in the order they were added.</summary>
    public static IQueryable<FoodItem> Sorted(this IQueryable<FoodItem> foods, FoodSort sort)
    {
        var bulgarian = Localizer.IsBulgarian;
        return sort switch
        {
            FoodSort.Newest => foods.OrderByDescending(f => f.Id),
            FoodSort.MostEnergy => foods.OrderByDescending(f => f.KcalPer100g).ThenBy(f => f.Id),
            FoodSort.MostProtein => foods.OrderByDescending(f => f.ProteinPer100g).ThenBy(f => f.Id),
            _ => foods.OrderBy(f => bulgarian ? f.NameBg ?? f.Name : f.Name).ThenBy(f => f.Id),
        };
    }
}

/// <summary>
/// How many foods the Search tab shows. The closest come first, so there are no pages: the list gets longer instead, up to
/// a number after which a better search helps more.
/// </summary>
public static class FoodSearchSteps
{
    public const int First = 20;
    public const int More = 40;
    public const int Most = 100;

    public static int Clamp(int asked) => Math.Clamp(asked, First, Most);
}
