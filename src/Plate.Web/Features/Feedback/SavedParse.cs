using Plate.Core.Nutrition;

namespace Plate.Web.Features.Feedback;

/// <summary>What was corrected in a saved parse, from its stored rows.</summary>
public static class SavedParse
{
    public static List<SavedItemOutcome> Items(string? parsed, string? resolved, string? saved, bool fromPhoto)
    {
        var read = parsed is null ? [] : FeedbackJson.Read<List<ParsedFoodItem>>(parsed) ?? [];
        var suggested = resolved is null ? [] : FeedbackJson.Read<List<ResolvedRow>>(resolved) ?? [];
        var rows = saved is null ? [] : FeedbackJson.Read<List<SavedRow>>(saved) ?? [];
        return [.. rows.Select((row, n) =>
        {
            var choseOther = suggested.ElementAtOrDefault(n)?.Choice is { } choice && row.FoodItemId == choice.Other.Id && suggested[n].FoodItemId != choice.Other.Id;
            // On a photo every amount counts as given (OpenRouterMealPhotoReader); only a note can state one.
            var amountGiven = (fromPhoto ? read.ElementAtOrDefault(n)?.GramsStated : read.ElementAtOrDefault(n)?.AmountGiven) ?? false;
            return new SavedItemOutcome(row.Corrections, amountGiven, choseOther);
        })];
    }

    /// <summary>Whether anything was corrected; answering cooked or raw isn't a correction, whichever way it was stored.</summary>
    public static bool Corrected(ParseCorrection overall, IReadOnlyCollection<SavedItemOutcome> items) =>
        items.Count > 0 ? items.Any(i => ParseCorrections.Effective(i).Corrections != ParseCorrection.None) : ParseCorrections.HasError(overall);
}
