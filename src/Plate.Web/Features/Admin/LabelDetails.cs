using System.Text.Json;
using Plate.Core.Domain;
using Plate.Web.Features.Feedback;
using Plate.Web.Features.Food;

namespace Plate.Web.Features.Admin;

/// <summary>A label scan for its page (SPEC 12): what was read beside what was saved, and what the reading said about itself.</summary>
/// <param name="Values">Empty when nothing was read; "Saved" is the same as "Read" when the food wasn't saved.</param>
/// <param name="Notes">The notes and warnings that the form showed.</param>
public record LabelDetails(string Per, IReadOnlyList<ComparedValue> Values, bool Saved, IReadOnlyList<string> Notes)
{
    private const string Empty = "empty";

    public static LabelDetails Of(LabelScanDetail scan)
    {
        if (scan.Values is null)
        {
            return new LabelDetails("", [], false, []);
        }

        var read = JsonSerializer.Deserialize<StoredLabelValues>(scan.Values, LabelScanService.Json)!;
        var saved = scan.Saved is null ? null : JsonSerializer.Deserialize<SavedLabelValues>(scan.Saved, LabelScanService.Json);
        var rows = new List<ComparedValue>();
        void Add(string label, decimal? was, decimal? now, Func<decimal, string> text, bool always = true)
        {
            if (always || was is not null || now is not null)
            {
                var before = was is { } w ? text(w) : Empty;
                rows.Add(new ComparedValue(label, before, saved is null ? before : now is { } n ? text(n) : Empty));
            }
        }

        var unit = read.Unit == FoodUnit.Millilitres ? "ml" : "g";
        // Scans saved before labels per 100 ml were kept have no unit; they were all per 100 g.
        var savedUnit = saved is null ? unit : saved.Unit == nameof(FoodUnit.Millilitres) ? "ml" : "g";
        if (unit != savedUnit)
        {
            rows.Add(new ComparedValue("Per", $"100 {unit}", $"100 {savedUnit}"));
        }

        Add("Energy", read.Kcal, saved?.Kcal, v => $"{ReportDetails.Number(v)} kcal");
        Add("Protein", read.Protein, saved?.Protein, ReportDetails.Grams);
        Add("Carbs", read.Carbs, saved?.Carbs, ReportDetails.Grams);
        Add("Fat", read.Fat, saved?.Fat, ReportDetails.Grams);
        Add("Saturated", read.SaturatedFat, saved?.SaturatedFat, ReportDetails.Grams, always: false);
        Add("Fiber", read.Fiber, saved?.Fiber, ReportDetails.Grams, always: false);
        Add("Serving", read.ServingGrams, saved?.ServingGrams, v => $"{ReportDetails.Number(v)} {savedUnit}", always: false);
        if (read.Category is not null || saved?.Category is not null)
        {
            var category = read.Category?.ToString() ?? Empty;
            rows.Add(new ComparedValue("Category", category, saved is null ? category : saved.Category ?? Empty));
        }

        return new LabelDetails(unit == savedUnit ? $" per 100 {unit}" : "", rows, saved is not null, [.. read.Notes ?? [], .. read.Warnings ?? []]);
    }
}
