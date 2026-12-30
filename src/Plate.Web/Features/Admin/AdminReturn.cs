using System.Text.RegularExpressions;

namespace Plate.Web.Features.Admin;

/// <summary>
/// Where the back link of a page leads that was opened from another opened page and not from its own list: a report's parse,
/// say, goes back to the report. The address carries it as "from", with the filters of the page it came from.
/// </summary>
public static partial class AdminReturn
{
    private const string Key = "from";

    /// <summary>
    /// Adds the way back to this page to a link to another one. A link to the page this one was opened from is that page's own
    /// address, so going to and fro doesn't make it longer each time.
    /// </summary>
    public static string To(string url, HttpRequest here) =>
        Of(here) is { } opener && opener.Url.Split('?')[0] == url.Split('?')[0] ? opener.Url : $"{url}{(url.Contains('?') ? '&' : '?')}{Key}={Uri.EscapeDataString($"{here.Path.Value!["/admin/".Length..]}{here.QueryString}")}";

    /// <summary>The page this one was opened from, with the back link's words; null when it was opened from its list.</summary>
    public static (string Url, string Label)? Of(HttpRequest here) =>
        here.Query[Key].ToString() is var from && Opened().Match(from) is { Success: true } page
            ? ("/admin/" + from, (page.Groups[1].Value + page.Groups[2].Value) switch { "feedback" => "Report", "errors" => "Error", "parses" => "Parse", "swaps" => "Swap", _ => "Label scan" })
            : null;

    /// <summary>This page's own "from", for a form on it.</summary>
    public static string Query(HttpRequest here) => Of(here) is null ? "" : $"&{Key}={Uri.EscapeDataString(here.Query[Key].ToString())}";

    [GeneratedRegex(@"^(?:(feedback|errors|parses|labels)/\d+|(swaps)/\d+/\d+)(\?.*)?$", RegexOptions.Singleline)]
    private static partial Regex Opened();
}
