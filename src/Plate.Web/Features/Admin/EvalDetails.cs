using Plate.Web.Features.Feedback;

namespace Plate.Web.Features.Admin;

/// <summary>One meal of a tried model in words, for its page (SPEC 12). The numbers in full are what the page copies.</summary>
public static class EvalDetails
{
    public static bool Agrees(EvalCaseResult c) => c.Error is null && ParseEvaluation.Agrees(c);

    /// <summary>"The same as saved", or what differs: "1 of 2 foods, 2 of 2 amounts, 420 kcal instead of 390".</summary>
    public static string Outcome(EvalCaseResult c)
    {
        if (c.Error is { } error)
        {
            return AdminWords.OfFailure(error);
        }

        if (Agrees(c))
        {
            return "The same as saved";
        }

        var s = c.Score;
        var words = new List<string> { $"{s.FoodAgreed} of {AdminWords.Count(s.Expected, "food", "foods")}", $"{s.GramsAgreed} of {AdminWords.Count(s.Expected, "amount", "amounts")}" };
        if (s.Extra > 0)
        {
            words.Add($"{s.Extra} too many");
        }

        if (c is { SavedTotals: { } saved, FreshTotals: { } now })
        {
            words.Add($"{ReportDetails.Number(Math.Round(now.Kcal))} kcal instead of {ReportDetails.Number(Math.Round(saved.Kcal))}");
        }

        return string.Join(", ", words);
    }

    /// <summary>A line per food: "Rye bread, 60 g (Bread, rye)".</summary>
    public static string Foods(IReadOnlyList<EvalFresh> foods) =>
        foods.Count == 0 ? "nothing" : string.Join('\n', foods.Select(f => $"{f.Description}, {ReportDetails.Grams(f.Grams)} ({(!f.Known ? "food not recorded" : f.FoodItemId is null ? "AI estimate" : f.MatchedName)})"));
}
