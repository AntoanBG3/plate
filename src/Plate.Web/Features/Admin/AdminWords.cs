using System.Globalization;
using System.Text.RegularExpressions;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Web.Features.Counting;
using Plate.Web.Features.Feedback;
using Plate.Web.Features.Localization;
using Plate.Web.Integrations;

namespace Plate.Web.Features.Admin;

/// <summary>The code's names in words, for the admin pages.</summary>
public static class AdminWords
{
    /// <summary>"Workout logging" for WorkoutLogging, "Wrong food, wrong amount" for two flags.</summary>
    public static string Of(Enum value) => value.ToString() switch
    {
        "WontFix" => "Won't do",
        var name => string.Join(", ", name.Split(", ").Select((part, i) => i == 0 ? Localizer.Humanize(part) : Localizer.Humanize(part).ToLowerInvariant())),
    };

    /// <summary>"Meals rated down", for the Inbox's filter.</summary>
    public static string OfKind(InboxKind kind) => kind switch
    {
        InboxKind.RatedDown => "Meals rated down",
        InboxKind.RatedUp => "Meals rated up",
        _ => Of(kind),
    };

    /// <summary>What was changed before saving a parse: "Another food, other amount".</summary>
    public static string OfCorrections(ParseCorrection corrections)
    {
        var words = string.Join(", ", new (ParseCorrection Flag, string Words)[]
        {
            (ParseCorrection.MatchChanged, "another food"), (ParseCorrection.StateChanged, "cooked or raw changed"), (ParseCorrection.GramsChanged, "other amount"),
            (ParseCorrection.ValuesEdited, "values edited"), (ParseCorrection.DescriptionEdited, "other name"), (ParseCorrection.Removed, "left out"),
        }.Where(c => corrections.HasFlag(c.Flag)).Select(c => c.Words));
        return words.Length == 0 ? "" : char.ToUpperInvariant(words[0]) + words[1..];
    }

    /// <summary>What somebody wrote, or for a rating without words what was wrong; then the meal that was rated.</summary>
    public static string OfReport(FeedbackRow report, string? meal)
    {
        var words = string.Join(": ", new[] { report.Message ?? (report.Reasons == ParseReason.None ? null : Of(report.Reasons)), meal is null ? null : $"“{meal}”" }.OfType<string>());
        return words.Length > 0 ? words : "No message";
    }

    /// <summary>"Food parser" for an AI call's stored task. The food namer has no setting of its own, so it isn't among the tasks.</summary>
    public static string OfTask(string task) => task == "namer" ? "Food names" : AiTasks.FromSlug(task) is { } known ? AiTasks.Title(known) : task;

    /// <summary>"12% corrected, 3% rated wrong"; for a label reader "28% edited, 10% failed".</summary>
    public static string OfRates(AiTask task, ModelStats stats) =>
        string.Join(", ", new[]
        {
            stats.CorrectionRate is { } corrected ? $"{Percent(corrected)} {(task == AiTask.Label ? "edited" : "corrected")}" : null,
            $"{Percent(stats.DownRate)} {(task == AiTask.Label ? "failed" : "rated wrong")}",
        }.OfType<string>());

    public static string Percent(decimal share) => $"{Math.Round(share * 100, MidpointRounding.AwayFromZero):0}%";

    /// <summary>"$1.24", "$0" for nothing and "&lt;$0.01" for less than a cent.</summary>
    public static string Dollars(decimal amount) => amount switch
    {
        0 => "$0",
        < 0.01m => "<$0.01",
        _ => amount.ToString("$0.00", CultureInfo.InvariantCulture),
    };

    /// <summary>What the daily totals count, in words.</summary>
    public static string OfTotal(string name) => name switch
    {
        FoodFeatures.Text => "Typed",
        FoodFeatures.Voice => "Voice",
        FoodFeatures.Photo => "Meal photo",
        FoodFeatures.Barcode => "Barcode",
        FoodFeatures.Label => "Label photo",
        FoodFeatures.Manual => "By hand",
        FoodFeatures.Search => "Search",
        FoodFeatures.Recent => "Recent",
        FoodFeatures.Quick => "Quick",
        FoodFeatures.SavedMeal => "Saved meal",
        ExternalCallCounter.OpenRouter => "OpenRouter",
        ExternalCallCounter.OpenFoodFacts => "Open Food Facts",
        ExternalCallCounter.Push => "Notifications",
        _ => name.Length == 0 ? "" : char.ToUpperInvariant(name[0]) + name[1..],
    };

    /// <summary>"24 to 30 Dec", or "28 Dec to 3 Jan".</summary>
    public static string Days(DateOnly from, DateOnly to) =>
        string.Create(CultureInfo.InvariantCulture, $"{from.ToString(from.Month == to.Month ? "%d" : "d MMM", CultureInfo.InvariantCulture)} to {to:d MMM}");

    /// <summary>"1 meal", "12 meals".</summary>
    public static string Count(long count, string one, string many) => $"{count} {(count == 1 ? one : many)}";

    /// <summary>"once", "6 times".</summary>
    public static string Times(int count) => count == 1 ? "once" : $"{count} times";

    /// <summary>"Invalid", "Operation", "Exception": the parts a long name of the code may be broken between.</summary>
    public static string[] Parts(string name) => Regex.Split(name, "(?<=[a-z])(?=[A-Z])");

    /// <summary>"Shared food change" for the audit log's shared-food-change.</summary>
    public static string OfAction(string action) =>
        action.Length == 0 ? "" : char.ToUpperInvariant(action[0]) + action[1..].Replace('-', ' ');

    /// <summary>"7 days" for the filters' 7d.</summary>
    public static string Period(string since) => since switch
    {
        "1d" => "1 day",
        "365d" => "1 year",
        _ when since.EndsWith('d') => $"{since[..^1]} days",
        _ => since,
    };
}
