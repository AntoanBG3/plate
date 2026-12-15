using System.Text.RegularExpressions;
using FluentAssertions;

namespace Plate.Web.Tests;

/// <summary>The CSP's script-src has no 'unsafe-inline', so pages must not depend on inline script.</summary>
public class ViewHygieneTests
{
    private static List<string> Offenders(string pattern) =>
        Directory.EnumerateFiles(Path.Combine(RepoPaths.Web, "Views"), "*.cshtml", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(Path.Combine(RepoPaths.Web, "wwwroot"), "*.html"))
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (f, i, line)))
            .Where(x => Regex.IsMatch(x.line, pattern, RegexOptions.IgnoreCase))
            .Select(x => $"{Path.GetFileName(x.f)}:{x.i + 1}")
            .ToList();

    [Fact]
    public void Views_have_no_inline_event_handlers() =>
        Offenders(@"\son[a-z]+\s*=\s*""").Should().BeEmpty();

    // JSON data blocks are not executed and are fine.
    [Fact]
    public void Pages_have_no_inline_scripts() =>
        Offenders(@"<script(?![^>]*(\bsrc=|type=""application/json""))[^>]*>").Should().BeEmpty();

    // Segmented controls fade in place across the whole app; the old sliding thumb (data-thumb) and dead "tall" class are gone.
    [Fact]
    public void Segmented_controls_use_the_standard_fade_markup() =>
        Offenders(@"\bdata-thumb\b|class=""[^""]*\bsegmented\b[^""]*\btall\b|class=""[^""]*\btall\b[^""]*\bsegmented\b").Should().BeEmpty();

    // .list resets its margin and comes after .section in app.css, so one element with both loses the section's space
    // and sits flush against the card above it (the entry page's Food row did).
    [Fact]
    public void Lists_and_sections_are_separate_elements() =>
        Offenders(@"class=""(?=[^""]*(?<![\w-])list(?![\w-]))(?=[^""]*(?<![\w-])section(?![\w-]))").Should().BeEmpty();

    // The admin area shows what users typed and what the parser made of it; all of it must go through Razor's encoding.
    [Fact]
    public void Admin_views_never_write_raw_html() =>
        Directory.EnumerateFiles(Path.Combine(RepoPaths.Web, "Views"), "*.cshtml", SearchOption.AllDirectories)
            .Where(f => Path.GetFileName(Path.GetDirectoryName(f))!.StartsWith("Admin", StringComparison.Ordinal) || Path.GetFileName(f).Contains("Admin") || Path.GetFileName(f) == "_ReportRows.cshtml")
            .Where(f => File.ReadAllText(f).Contains("Html.Raw"))
            .Should().BeEmpty();
}
