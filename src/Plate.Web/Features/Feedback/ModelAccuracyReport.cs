using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Core.Text;
using Plate.Web.Data;
using Plate.Web.Integrations;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Features.Feedback;

/// <summary>
/// Correction and thumbs-down rates per model over the last 90 days (SPEC 11). Pooled across all accounts, like
/// the model setting itself; only counts leave this class, never anyone's entries.
/// </summary>
public class ModelAccuracyReport(AppDbContext db, TimeProvider time)
{
    public static readonly TimeSpan Window = TimeSpan.FromDays(90);

    public async Task<Dictionary<string, ModelStats>> ForAsync(AiTask task, CancellationToken ct)
    {
        var since = time.GetUtcNow() - Window;
        if (task is not (AiTask.Parser or AiTask.Matcher or AiTask.Label or AiTask.Photo))
        {
            // Parse runs record the estimator per row, not per run, and nothing is kept about how the others did; no rates yet.
            return [];
        }

        if (task == AiTask.Label)
        {
            // For labels: "corrected" is a saved scan with any value changed, "rated down" a read that failed.
            var scans = await db.LabelScans.IgnoreQueryFilters()
                .Where(s => s.CreatedAt >= since)
                .Select(s => new RunOutcome(s.Model, s.FoodItemId != null || s.Saved != null, s.Edited, s.Error != null))
                .ToListAsync(ct);
            return ModelAccuracy.Summarize(scans);
        }

        var feedback = db.Feedback.IgnoreQueryFilters();
        var runs = await db.ParseRuns.IgnoreQueryFilters()
            .Where(r => r.CreatedAt >= since && r.ParserError == null)
            // The matcher works on both; the parser and the photo model each answer for their own.
            .Where(r => task == AiTask.Matcher || r.FromPhoto == (task == AiTask.Photo))
            .Select(r => new
            {
                r.AiModel,
                r.MatchModel,
                Confirmed = r.ConfirmedAt != null,
                r.Corrections,
                RatedDown = feedback.Any(f => f.ParseRunId == r.Id && f.Rating == FeedbackRating.Down),
            })
            .ToListAsync(ct);
        return ModelAccuracy.Summarize(runs.Select(r => new RunOutcome(
            task != AiTask.Matcher ? r.AiModel ?? "?" : r.MatchModel is { } matcher ? ModelId.WithoutDate(matcher) : AiTasks.Off, r.Confirmed, ParseCorrections.HasError(r.Corrections), r.RatedDown)));
    }
}
