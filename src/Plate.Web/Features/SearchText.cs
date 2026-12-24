namespace Plate.Web.Features;

/// <summary>What was typed in a search field, made ready for ILIKE.</summary>
public static class SearchText
{
    /// <summary>The escape character the patterns are written with; it goes as the last argument of ILike.</summary>
    public const string Escape = "\\";

    private const int MaxWords = 8;

    /// <summary>The words, with % and _ meaning themselves.</summary>
    public static IEnumerable<string> Words(string? text) =>
        (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Take(MaxWords)
            .Select(w => w.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_"));
}
