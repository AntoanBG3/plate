namespace Plate.Core.Nutrition;

/// <summary>What the user changed on the Check foods screen before saving an item (SPEC 11).</summary>
[Flags]
public enum ParseCorrection
{
    None = 0,
    Removed = 1,
    GramsChanged = 2,
    ValuesEdited = 4,
    DescriptionEdited = 8,
    MatchChanged = 16,
    StateChanged = 32,
}

/// <summary>One row as the confirmation list suggested it.</summary>
/// <param name="FoodName">The matched food's English name, for telling two database rows of the same food apart from different foods.</param>
/// <param name="AlternateStateFoodItemId">The offered cooked/raw counterpart food id, when "When did you weigh it?" was shown.</param>
/// <param name="AlternateStatePer100">The offered cooked/raw counterpart's per-100 g values.</param>
public record SuggestedItem(string Description, decimal Grams, Per100g Per100, int? FoodItemId, string? FoodName = null,
    int? AlternateStateFoodItemId = null, Per100g? AlternateStatePer100 = null);

/// <summary>The same row as the user submitted it.</summary>
public record SavedItem(bool Included, string Description, decimal Grams, Per100g Per100, int? FoodItemId);

/// <summary>One saved item's inputs for breaking down parse corrections in the digest (SPEC 11).</summary>
public record SavedItemOutcome(ParseCorrection Corrections, bool AmountGiven, bool ChoseOtherState = false);

/// <summary>
/// Item-level breakdown of confirmed parses: separates guessed-amount adjustments and cooked/raw answers from
/// food/value/removal errors and stated-amount fixes.
/// </summary>
public record ParseCorrectionBreakdown(int TotalItems, int Untouched, int GuessedAmountFixed, int StatedAmountFixed, int FoodErrors, int StateChosen)
{
    public static ParseCorrectionBreakdown Summarize(IEnumerable<SavedItemOutcome> items)
    {
        int total = 0, untouched = 0, guessedAmount = 0, statedAmount = 0, foodErrors = 0, stateChosen = 0;
        foreach (var item in items)
        {
            total++;
            var (effective, choseState) = ParseCorrections.Effective(item);

            if (choseState)
            {
                stateChosen++;
            }

            var hasFoodError = (effective & (ParseCorrection.Removed | ParseCorrection.MatchChanged | ParseCorrection.ValuesEdited | ParseCorrection.DescriptionEdited)) != ParseCorrection.None;
            var hasGrams = effective.HasFlag(ParseCorrection.GramsChanged);
            if (hasFoodError)
            {
                foodErrors++;
            }

            if (hasGrams)
            {
                if (item.AmountGiven)
                {
                    statedAmount++;
                }
                else
                {
                    guessedAmount++;
                }
            }

            if (!hasFoodError && !hasGrams && !choseState)
            {
                untouched++;
            }
        }

        return new ParseCorrectionBreakdown(total, untouched, guessedAmount, statedAmount, foodErrors, stateChosen);
    }
}

public static class ParseCorrections
{
    private const decimal GramsMinChange = 10m;
    private const decimal GramsMinFraction = 0.10m;

    // The number inputs show at most two decimals, so smaller differences are formatting, not edits.
    private const decimal ValueTolerance = 0.005m;

    /// <summary>Whether these flags include an actual correction rather than only answering the cooked/raw question.</summary>
    public static bool HasError(ParseCorrection corrections) => (corrections & ~ParseCorrection.StateChanged) != ParseCorrection.None;

    /// <summary>
    /// Separates answering "When did you weigh it?" from real corrections, including older runs saved before
    /// <see cref="ParseCorrection.StateChanged"/> existed (which recorded MatchChanged and ValuesEdited).
    /// </summary>
    public static (ParseCorrection Corrections, bool ChoseState) Effective(SavedItemOutcome item)
    {
        var c = item.Corrections;
        var legacyState = item.ChoseOtherState && !c.HasFlag(ParseCorrection.StateChanged) && c.HasFlag(ParseCorrection.MatchChanged);
        var choseState = c.HasFlag(ParseCorrection.StateChanged) || legacyState;
        var effective = legacyState
            ? c & ~(ParseCorrection.MatchChanged | ParseCorrection.ValuesEdited)
            : c & ~ParseCorrection.StateChanged;
        return (effective, choseState);
    }

    /// <summary>
    /// Compares each suggested row with the submitted row at the same index. A row missing from the submission
    /// counts as removed; submitted rows beyond the suggestion are ignored (the form never adds rows).
    /// </summary>
    public static IReadOnlyList<ParseCorrection> PerItem(IReadOnlyList<SuggestedItem> suggested, IReadOnlyList<SavedItem> saved) =>
        suggested.Select((s, n) => n < saved.Count ? Compare(s, saved[n]) : ParseCorrection.Removed).ToList();

    public static ParseCorrection Overall(IEnumerable<ParseCorrection> items) =>
        items.Aggregate(ParseCorrection.None, (all, item) => all | item);

    private static ParseCorrection Compare(SuggestedItem s, SavedItem saved)
    {
        if (!saved.Included)
        {
            return ParseCorrection.Removed;
        }

        var result = ParseCorrection.None;
        var gramsMoved = Math.Abs(saved.Grams - s.Grams);
        if (gramsMoved > GramsMinChange && gramsMoved > s.Grams * GramsMinFraction)
        {
            result |= ParseCorrection.GramsChanged;
        }

        var choseOtherState = s.AlternateStateFoodItemId is { } alt && saved.FoodItemId == alt && s.FoodItemId != alt;
        var expectedPer100 = choseOtherState && s.AlternateStatePer100 is { } altPer100 ? altPer100 : s.Per100;
        if (Differs(expectedPer100.Kcal, saved.Per100.Kcal) || Differs(expectedPer100.Protein, saved.Per100.Protein)
            || Differs(expectedPer100.Carbs, saved.Per100.Carbs) || Differs(expectedPer100.Fat, saved.Per100.Fat))
        {
            result |= ParseCorrection.ValuesEdited;
        }

        // Picking another food (or answering the cooked/raw question) renames the row after it, so a new name only
        // counts as an edit on the same food.
        if (s.FoodItemId == saved.FoodItemId && Normalize(s.Description) != Normalize(saved.Description))
        {
            result |= ParseCorrection.DescriptionEdited;
        }

        if (choseOtherState)
        {
            result |= ParseCorrection.StateChanged;
        }
        else if (s.FoodItemId != saved.FoodItemId)
        {
            result |= ParseCorrection.MatchChanged;
        }

        return result;
    }

    private static bool Differs(decimal a, decimal b) => Math.Abs(Math.Round(a, 2) - Math.Round(b, 2)) > ValueTolerance;

    internal static string Normalize(string text) =>
        string.Join(' ', text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).ToLowerInvariant();
}
