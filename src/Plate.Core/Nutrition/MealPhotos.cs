using System.Globalization;

namespace Plate.Core.Nutrition;

/// <summary>Reads the foods on a photo of a meal (SPEC 6.10), as the food parser reads them from text.</summary>
public interface IMealPhotoReader
{
    Task<bool> IsAvailableAsync(CancellationToken ct);

    /// <param name="note">What the user wrote with the photo ("half of it", "cooked in butter"), or null.</param>
    Task<FoodParseResult> ReadAsync(LabelImage photo, string? note, CancellationToken ct);
}

public static class MealPhotos
{
    public const int MaxBytes = 2 * 1024 * 1024;

    /// <summary>
    /// The foods as a person would have typed them ("180 г пилешко филе, 150 г ориз"). It is shown where a typed meal's
    /// text is and can be edited and read again, so it is cut between foods, never inside one.
    /// </summary>
    public static string Describe(IEnumerable<ParsedFoodItem> items, bool bulgarian, int maxLength)
    {
        var text = "";
        foreach (var item in items)
        {
            var unit = item.Liquid ? bulgarian ? "мл" : "ml" : bulgarian ? "г" : "g";
            var food = $"{Math.Round(item.Grams).ToString(CultureInfo.InvariantCulture)} {unit} {item.NameOriginal}";
            var next = text.Length == 0 ? food : $"{text}, {food}";
            if (next.Length > maxLength)
            {
                break;
            }

            text = next;
        }

        return text;
    }
}
