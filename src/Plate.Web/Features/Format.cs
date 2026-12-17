using System.Globalization;

namespace Plate.Web.Features;

public static class Format
{
    public static string Kg(this decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    public static string Kg(this decimal value, int decimals) =>
        decimal.Round(value, decimals, MidpointRounding.AwayFromZero).ToString("0.##", CultureInfo.InvariantCulture);

    public static string Elapsed(this TimeSpan span) =>
        span.TotalHours >= 1 ? $"{(int)span.TotalHours} h {span.Minutes} min" : $"{Math.Max(0, span.Minutes)} min";

    /// <summary>A running workout's time, as session.js writes it: 32:14, then 1:05:09 past an hour.</summary>
    public static string Clock(TimeSpan span)
    {
        var total = (int)Math.Max(0, span.TotalSeconds);
        return total >= 3600 ? $"{total / 3600}:{total / 60 % 60:00}:{total % 60:00}" : $"{total / 60}:{total % 60:00}";
    }

    public static string Rest(int seconds) => $"{seconds / 60}:{seconds % 60:00}";
}
