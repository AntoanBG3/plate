using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Web.Features.Feedback;
using Plate.Web.Features.Localization;

namespace Plate.Web.Features.Admin;

/// <param name="Block">A longer value that goes under its label instead of beside it.</param>
public record DetailRow(string Label, string Value, bool Block = false);

/// <summary>One value of a food as it was suggested and as it was saved.</summary>
public record ComparedValue(string Label, string Suggested, string Saved)
{
    public bool Changed => Suggested != Saved;
}

/// <summary>One food of a parse: what was suggested, and what was saved.</summary>
/// <param name="Suggested">The food, the amount and its energy, in one line.</param>
/// <param name="Outcome">"Saved as suggested", "Left out" or what was changed; empty when the meal wasn't saved.</param>
/// <param name="Rated">Whether the report is about this food.</param>
/// <param name="Values">Both sides of a food that was saved with changes; empty for any other.</param>
/// <param name="Foods">The foods it was suggested and saved as, once each, for links to the ones that have a page.</param>
public record ParsedFood(string Name, string Suggested, string Outcome, bool Changed, bool Rated, IReadOnlyList<ComparedValue> Values, IReadOnlyList<int> Foods);

/// <summary>What came with a report, as labelled rows for its page (SPEC 12). The stored JSON is copied from the page as it is.</summary>
public static class ReportDetails
{
    /// <summary>"iPhone · aea2209", from the page's own details.</summary>
    public static string Device(JsonNode? context) =>
        string.Join(" · ", new[] { DeviceName(Text(context?["userAgent"])), Text(context?["version"]) }.OfType<string>());

    /// <summary>The page the report was written on.</summary>
    public static string? Page(JsonNode? context) => Text(context?["page"]);

    /// <summary>The phone, the browser and the app as they were when the report was written.</summary>
    public static List<DetailRow> Phone(JsonNode? context)
    {
        var rows = new List<DetailRow>();
        foreach (var (key, label) in new[]
        {
            ("viewport", "Screen"), ("standalone", "Installed"), ("language", "Language"),
            ("theme", "Theme"), ("localTime", "Their time"), ("traceId", "Trace"), ("userAgent", "Browser"),
        })
        {
            if (Text(context?[key]) is { } value)
            {
                rows.Add(new DetailRow(label, key == "localTime" && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, out var at) ? AdminTime.Exact(at) : value, Block: key == "userAgent"));
            }
        }

        if (context?["recentErrors"] is { } errors)
        {
            var lines = errors is JsonArray list ? list.Select(e => e is JsonObject o && Text(o["message"]) is { } m ? $"{m}{(Text(o["page"]) is { } p ? $" ({p})" : "")}" : Text(e)) : [Text(errors)];
            rows.Add(new DetailRow("Recent errors", string.Join('\n', lines.OfType<string>()), Block: true));
        }

        return rows;
    }

    /// <summary>What the report is about, as the user saw it.</summary>
    public static List<DetailRow> About(JsonNode? context) => context?["about"] is not JsonObject about ? []
        : [.. about.Where(p => p.Key != "kind").Select(p => p.Value is JsonObject or JsonArray
            ? new DetailRow(Label(p.Key), p.Value.ToJsonString(FeedbackJson.Options), Block: true)
            : new DetailRow(Label(p.Key), Text(p.Value) ?? "none"))];

    public static List<ParsedFood> Foods(ParseRunDetail run, int? ratedItem)
    {
        var suggested = run.Resolved.Deserialize<List<ResolvedRow>>(FeedbackJson.Options) ?? [];
        var saved = run.Saved.Deserialize<List<SavedRow>>(FeedbackJson.Options);
        return [.. suggested.Select((s, i) =>
        {
            var row = saved?.ElementAtOrDefault(i);
            var changed = row is { Included: true } && row.Corrections != ParseCorrection.None;
            return new ParsedFood(s.Description, $"{s.MatchedName ?? Estimate}, {Grams(s.Grams)}, {Energy(s.Per100, s.Grams)}",
                row is null ? "" : !row.Included ? "Left out" : changed ? AdminWords.OfCorrections(row.Corrections) : "Saved as suggested",
                row is { Included: false } || changed, ratedItem == i, changed ? Compare(s, row!, run.SavedFoods) : [],
                [.. new[] { s.FoodItemId, row is { Included: true } ? row.FoodItemId : null }.OfType<int>().Distinct()]);
        })];
    }

    /// <summary>What was suggested for each food when the meal was typed.</summary>
    public static List<EvalFresh> Then(ParseRunDetail run) =>
        [.. (run.Resolved.Deserialize<List<ResolvedRow>>(FeedbackJson.Options) ?? []).Select(s => new EvalFresh(s.Description, s.Grams, s.FoodItemId, s.MatchedName))];

    private const string Estimate = "AI estimate";

    /// <summary>The food, amount and energy always, and the name and the values per 100 g that differ.</summary>
    private static List<ComparedValue> Compare(ResolvedRow s, SavedRow row, IReadOnlyDictionary<int, string>? foods)
    {
        var food = row.FoodItemId is not { } id ? Estimate : id == s.FoodItemId ? s.MatchedName ?? Estimate : foods?.GetValueOrDefault(id) ?? row.Description;
        ComparedValue[] differing =
        [
            new("Name", s.Description, row.Description),
            new("kcal/100 g", Number(s.Per100.Kcal), Number(row.Per100.Kcal)),
            new("Protein/100 g", Grams(s.Per100.Protein), Grams(row.Per100.Protein)),
            new("Carbs/100 g", Grams(s.Per100.Carbs), Grams(row.Per100.Carbs)),
            new("Fat/100 g", Grams(s.Per100.Fat), Grams(row.Per100.Fat)),
        ];
        return
        [
            new("Food", s.MatchedName ?? Estimate, food),
            new("Amount", Grams(s.Grams), Grams(row.Grams)),
            new("Energy", Energy(s.Per100, s.Grams), Energy(row.Per100, row.Grams)),
            .. differing.Where(v => v.Changed),
        ];
    }

    private static string Energy(Per100g per100, decimal grams) => $"{Math.Round(per100.Kcal * grams / 100)} kcal";

    /// <summary>How the parse ran: which model did what, and how long it took.</summary>
    public static List<DetailRow> Run(ParseRunDetail run)
    {
        var rows = new List<DetailRow> { new(run.FromPhoto ? "Read the photo" : "Read the text", Took(run.AiModel, run.ParserMs)), new("Chose the foods", Took(run.MatchModel ?? "ranking only", run.MatchMs)) };
        if (run.EstimateMs is { } estimate)
        {
            rows.Add(new DetailRow("Estimated the rest", Took(null, estimate)));
        }

        if (run.NamerMs is { } names)
        {
            rows.Add(new DetailRow("Named the foods", Took(null, names)));
        }

        if (run.TotalMs is { } total)
        {
            rows.Add(new DetailRow("All together", Took(null, total)));
        }

        return rows;
    }

    /// <summary>"google/gemini-helium, 0.9 s".</summary>
    internal static string Took(string? model, int ms) => (model is null ? "" : model + ", ") + (ms / 1000m).ToString("0.0", CultureInfo.InvariantCulture) + "\u00a0s";

    internal static string Grams(decimal grams) => Number(grams) + " g";

    internal static string Number(decimal value) => value.ToString("0.#", CultureInfo.InvariantCulture);

    private static string? DeviceName(string? agent) => agent is null ? null
        : new[] { ("iPhone", "iPhone"), ("iPad", "iPad"), ("Android", "Android"), ("Windows", "Windows"), ("Macintosh", "Mac"), ("Linux", "Linux") }
            .Where(d => agent.Contains(d.Item1, StringComparison.Ordinal)).Select(d => d.Item2).FirstOrDefault() ?? "another device";

    /// <summary>"Protein per 100 g" for proteinPer100g.</summary>
    private static string Label(string key) => Localizer.Humanize(char.ToUpperInvariant(key[0]) + key[1..]).Replace("per100g", "per 100 g");

    private static string? Text(JsonNode? value) => value switch
    {
        null => null,
        JsonValue v when v.TryGetValue(out bool yes) => yes ? "yes" : "no",
        JsonValue v => v.ToString(),
        _ => value.ToJsonString(FeedbackJson.Options),
    };
}
