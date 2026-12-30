using Microsoft.Extensions.Caching.Memory;
using Plate.Web.Features.Feedback;

namespace Plate.Web.Features.Admin;

/// <summary>What an answer in the admin area changed, kept for the toast's Undo.</summary>
/// <param name="Url">The page it was given on, which Undo goes back to.</param>
/// <param name="Reply">The reply that was typed, to have it in the field again.</param>
public record GivenAnswer(string Url, ReportBefore? Report = null, ErrorBefore? Error = null, string? Reply = null);

/// <summary>
/// Keeps the last answers in memory under a random name that only the toast knows (SPEC 12). They last a few minutes,
/// longer than the toast; a restart loses them, and the toast then says that Undo didn't go through.
/// </summary>
public class AnswerUndo(IMemoryCache cache)
{
    private static readonly TimeSpan Kept = TimeSpan.FromMinutes(5);

    public string Keep(GivenAnswer answer)
    {
        var name = Guid.NewGuid();
        cache.Set((nameof(AnswerUndo), name), answer, Kept);
        return $"/admin/undo/{name:N}";
    }

    /// <summary>The answer, once.</summary>
    public GivenAnswer? Take(Guid name)
    {
        var answer = cache.Get<GivenAnswer>((nameof(AnswerUndo), name));
        cache.Remove((nameof(AnswerUndo), name));
        return answer;
    }
}
