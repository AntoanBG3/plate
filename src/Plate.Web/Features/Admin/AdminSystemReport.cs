using Plate.Web.Features.Feedback;
using Plate.Web.ViewModels;

namespace Plate.Web.Features.Admin;

public static class AdminSystemReport
{
    /// <summary>The list its pages stand beside, which two controllers show.</summary>
    public const string List = "~/Views/Admin/_System.cshtml";

    /// <summary>What the System place shows: the last seven days in numbers, and when this unlock ends.</summary>
    public static async Task<AdminSystem> SystemAsync(this FeedbackAdmin feedback, HttpContext http, DateTimeOffset now, CancellationToken ct) =>
        new(await feedback.DigestAsync(now.AddDays(-7), ct), AdminUnlock.Current(http)?.Expires);
}
