using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Html;
using Plate.Core.Time;
using Plate.Web.Features.Profile;

namespace Plate.Web.Features.Admin;

/// <summary>Times in the admin area's pages, in the account's own time zone.</summary>
public class AdminTime(UserTime zone, TimeProvider clock)
{
    /// <summary>"2 h ago", for a list. The page a row opens says when exactly.</summary>
    public async Task<IHtmlContent> AgoAsync(DateTimeOffset at)
    {
        var local = await zone.LocalAsync(at);
        return Element(at, TimeAgo.Text(local, await zone.LocalAsync(clock.GetUtcNow())), Exact(local));
    }

    /// <summary>"29 Dec 2026, 14:05".</summary>
    public async Task<IHtmlContent> ExactAsync(DateTimeOffset at) => Element(at, Exact(await zone.LocalAsync(at)), null);

    /// <summary>"14:05", for a list that has the day above it.</summary>
    public async Task<IHtmlContent> ClockAsync(DateTimeOffset at)
    {
        var local = await zone.LocalAsync(at);
        return Element(at, local.ToString("HH:mm", CultureInfo.InvariantCulture), Exact(local));
    }

    /// <summary>The day something happened on.</summary>
    public async Task<DateOnly> DayOfAsync(DateTimeOffset at) => DateOnly.FromDateTime((await zone.LocalAsync(at)).DateTime);

    /// <summary>"today", "yesterday", "12 Dec", or "12 Dec 2025" for another year.</summary>
    public async Task<string> DayAsync(DateOnly day)
    {
        var today = await DayOfAsync(clock.GetUtcNow());
        return (today.DayNumber - day.DayNumber) switch
        {
            0 => "today",
            1 => "yesterday",
            _ => day.ToString(day.Year == today.Year ? "d MMM" : "d MMM yyyy", CultureInfo.InvariantCulture),
        };
    }

    internal static string Exact(DateTimeOffset local) => local.ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture);

    private static HtmlString Element(DateTimeOffset at, string text, string? title) =>
        new($"<time datetime=\"{at.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}\"{(title is null ? "" : $" title=\"{WebUtility.HtmlEncode(title)}\"")}>{WebUtility.HtmlEncode(text)}</time>");
}
