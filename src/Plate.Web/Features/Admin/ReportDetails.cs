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

/// <summary>One food of a parse: what was suggested, and what was saved.</summary>
/// <param name="Saved">Null when the meal wasn't saved.</param>
/// <param name="Rated">Whether the report is about this food.</param>
public record ParsedFood(string Name, string Suggested, string? Saved, bool Changed, bool Rated);

/// <summary>What came with a report, as labelled rows for its page (SPEC 12). The stored JSON is copied from the page as it is.</summary>
public static class ReportDetails
{
    /// <summary>"iPhone · aea2209", from the page's own details.</summary>
    public static string Device(JsonNode? context) =>
        string.Join(" · ", new[] { DeviceName(Text(context?["userAgent"])), Text(context?["version"]) }.OfType<string>());

    /// <summary>The phone, the browser and the app as they were when the report was written.</summary>
    public static List<DetailRow> Phone(JsonNode? context)
    {
        var rows = new List<DetailRow>();
        foreach (var (key, label) in new[]
        {
            ("page", "Page"), ("version", "App version"), ("viewport", "Screen"), ("standalone", "Installed"), ("language", "Language"),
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
            return new ParsedFood(s.Description, $"{Grams(s.Grams)}, {s.MatchedName ?? "estimated"}",
                row is null ? null : !row.Included ? "Left out" : row.Corrections == ParseCorrection.None ? "Saved as suggested"
                    : $"Saved as {row.Description}, {Grams(row.Grams)}: {AdminWords.Of(row.Corrections).ToLowerInvariant()}",
                row is not null && (!row.Included || row.Corrections != ParseCorrection.None), ratedItem == i);
        })];
    }

    private static string Grams(decimal grams) => grams.ToString("0.#", CultureInfo.InvariantCulture) + " g";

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
