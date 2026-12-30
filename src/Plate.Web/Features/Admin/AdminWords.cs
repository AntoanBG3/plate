using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Web.Features.Feedback;
using Plate.Web.Features.Localization;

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

    /// <summary>What somebody wrote; for a rating without words, what was typed and what was wrong with it.</summary>
    public static string OfReport(FeedbackRow report, string? meal)
    {
        if (report.Message is not null)
        {
            return report.Message;
        }

        var words = string.Join(": ", new[] { meal is null ? null : $"“{meal}”", report.Reasons == ParseReason.None ? null : Of(report.Reasons).ToLowerInvariant() }.OfType<string>());
        return words.Length > 0 ? words : "No message";
    }

    /// <summary>"once", "6 times".</summary>
    public static string Times(int count) => count == 1 ? "once" : $"{count} times";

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
