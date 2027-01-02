using System.Globalization;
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

    /// <summary>A set in one line: "80 × 8", "80 × 8 @8.5", "10 × 45 s", or "45 s" for a timed set without weight.</summary>
    public static string Set(LoggedSet set, bool rpe = false)
    {
        var amount = set.Seconds is { } s ? $"{s}{SecondsUnit}" : set.RepsRight is { } right && right != set.Reps ? $"{set.Reps}/{right}" : set.Reps.ToString(CultureInfo.InvariantCulture);
        return (set.Seconds is not null && set.WeightKg == 0 ? amount : $"{set.WeightKg.Kg()} × {amount}")
            + (rpe && set.Rpe is { } r ? $" @{r.ToString("0.#", CultureInfo.InvariantCulture)}" : "");
    }

    /// <summary>What follows a number of seconds, with its space.</summary>
    public static string SecondsUnit => Localization.Localizer.IsBulgarian ? " с" : " s";

    public static string Rest(int seconds) => $"{seconds / 60}:{seconds % 60:00}";
}
