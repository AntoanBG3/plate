using System.Globalization;
using Plate.Core.Domain;
using Plate.Core.Training;

namespace Plate.Web.Features;

public static class Format
{
    public static string Kg(this decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    public static string Kg(this decimal value, int decimals) =>
        decimal.Round(value, decimals, MidpointRounding.AwayFromZero).ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>A running workout's time, as session.js writes it: 32:14, then 1:05:09 past an hour.</summary>
    public static string Clock(TimeSpan span)
    {
        var total = (int)Math.Max(0, span.TotalSeconds);
        return total >= 3600 ? $"{total / 3600}:{total / 60 % 60:00}:{total % 60:00}" : $"{total / 60}:{total % 60:00}";
    }

    /// <summary>A set in one line: "80 × 8", "80 × 8 @8.5", "80 × 8 (1.5 left)", "10 × 45 s", or "45 s" for a timed set without weight.</summary>
    /// <param name="effort">The scale to show its rating on; null leaves the rating out.</param>
    public static string Set(LoggedSet set, EffortScale? effort = null)
    {
        var amount = set.Seconds is { } s ? $"{s}{SecondsUnit}" : set.RepsRight is { } right && right != set.Reps ? $"{set.Reps}/{right}" : set.Reps.ToString(CultureInfo.InvariantCulture);
        return (set.Seconds is not null && set.WeightKg == 0 ? amount : $"{set.WeightKg.Kg()} × {amount}")
            + (effort, set.Rpe) switch
            {
                (EffortScale.Rpe, { } rpe) => $" @{Rating(EffortScale.Rpe, rpe)}",
                (EffortScale.Rir, { } rpe) => $" ({Rating(EffortScale.Rir, rpe)} {(Localization.Localizer.IsBulgarian ? "в запас" : "left")})",
                _ => "",
            };
    }

    /// <summary>Several sets in a row, which wraps between them and never inside one.</summary>
    public static string Sets(IEnumerable<LoggedSet> sets, EffortScale? effort = null) =>
        string.Join("\u00a0· ", sets.Select(s => Set(s, effort).Replace(' ', '\u00a0')));

    /// <summary>A stored RPE as the account's scale writes it.</summary>
    public static string Rating(EffortScale scale, decimal rpe) => Effort.On(scale, rpe).ToString("0.#", CultureInfo.InvariantCulture);

    /// <summary>What follows a number of seconds, with its space.</summary>
    public static string SecondsUnit => Localization.Localizer.IsBulgarian ? " с" : " s";

    public static string Rest(int seconds) => $"{seconds / 60}:{seconds % 60:00}";
}
