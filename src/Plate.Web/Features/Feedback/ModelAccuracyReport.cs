using Microsoft.EntityFrameworkCore;
using Plate.Core.Admin;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Core.Text;
using Plate.Web.Data;
using Plate.Web.Features.Admin;
using Plate.Web.Integrations;

namespace Plate.Web.Features.Feedback;

/// <summary>
/// Correction and thumbs-down rates per model over the last 90 days (SPEC 11). Pooled across all accounts, like
/// the model setting itself; only counts leave this class, never anyone's entries.
/// </summary>
public class ModelAccuracyReport(AppDbContext db, TimeProvider time)
{
    public static readonly TimeSpan Window = TimeSpan.FromDays(90);

    /// <summary>The name of the effort among the settings of <see cref="ChangesAsync"/>; the model's own is <see cref="Model"/>.</summary>
    public const string Effort = "effort", Model = "model";

    /// <summary>
    /// How often what the task gave was corrected before and after each change of its model or effort in the last 90 days,
    /// from the audit log. Empty for a task whose results aren't compared with what was saved.
    /// </summary>
    public async Task<List<ModelChange>> ChangesAsync(AiTask task, CancellationToken ct)
    {
        if (task is not (AiTask.Parser or AiTask.Matcher or AiTask.Label or AiTask.Photo))
        {
            return [];
        }

        // One more side back, for where the first change's own begins, and one more for what was saved in it.
        var now = time.GetUtcNow();
        var since = now - Window - ModelChanges.Side;
        var audits = await db.AdminAudit.AsNoTracking()
            .Where(a => a.At >= since && (a.Action == AuditActions.ModelSet || a.Action == AuditActions.EffortSet) && a.Target != null && a.Detail != null)
            .Select(a => new { a.At, a.Action, a.Target, a.Detail }).ToListAsync(ct);
        var changes = audits.Select(a => (Task: AiTasks.FromSlug(a.Target!), a.At, a.Action, Sides: a.Detail!.Split(" -> ")))
            .Where(a => a.Task is not null && a.Sides.Length == 2).ToList();
        // The tasks that work on the same meals.
        AiTask[] beside = task == AiTask.Label ? [] : task == AiTask.Matcher ? [AiTask.Parser, AiTask.Photo, AiTask.Estimator] : [AiTask.Matcher, AiTask.Estimator];

        var savedSince = since - ModelChanges.Side;
        var saved = task == AiTask.Label
            ? await db.LabelScans.IgnoreQueryFilters().Where(s => s.CreatedAt >= savedSince && (s.FoodItemId != null || s.Saved != null))
                .Select(s => new SavedOutcome(s.CreatedAt, s.Edited)).ToListAsync(ct)
            : (await db.ParseRuns.IgnoreQueryFilters().Where(r => r.CreatedAt >= savedSince && r.ConfirmedAt != null)
                .Where(r => task == AiTask.Matcher || r.FromPhoto == (task == AiTask.Photo))
                .Select(r => new { r.CreatedAt, r.Corrections, Resolved = (r.Corrections & ParseCorrection.MatchChanged) != 0 ? r.Resolved : null, Saved = (r.Corrections & ParseCorrection.MatchChanged) != 0 ? r.Saved : null })
                .ToListAsync(ct))
                .ConvertAll(r => new SavedOutcome(r.CreatedAt, Corrected(r.Corrections, r.Resolved, r.Saved)));
        return ModelChanges.Compare(
            changes.Where(c => c.Task == task).Select(c => new SettingChange(c.At, c.Action == AuditActions.EffortSet ? Effort : Model, c.Sides[0], c.Sides[1])),
            changes.Where(c => beside.Contains(c.Task!.Value)).Select(c => (AiTasks.Title(c.Task!.Value), new SettingChange(c.At, c.Action, c.Sides[0], c.Sides[1]))),
            saved, now).FindAll(c => c.At >= now - Window);
    }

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
            // A parse with a warning (a food left out for impossible values) could still be saved.
            .Where(r => r.CreatedAt >= since && (r.ParserError == null || r.ConfirmedAt != null))
            // The matcher works on both; the parser and the photo model each answer for their own.
            .Where(r => task == AiTask.Matcher || r.FromPhoto == (task == AiTask.Photo))
            .Select(r => new
            {
                r.AiModel,
                r.MatchModel,
                Confirmed = r.ConfirmedAt != null,
                r.Corrections,
                Resolved = (r.Corrections & ParseCorrection.MatchChanged) != 0 ? r.Resolved : null,
                Saved = (r.Corrections & ParseCorrection.MatchChanged) != 0 ? r.Saved : null,
                RatedDown = feedback.Any(f => f.ParseRunId == r.Id && f.Rating == FeedbackRating.Down),
            })
            .ToListAsync(ct);
        return ModelAccuracy.Summarize(runs.Select(r => new RunOutcome(
            task != AiTask.Matcher ? r.AiModel ?? "?" : r.MatchModel is { } matcher ? ModelId.WithoutDate(matcher) : AiTasks.Off, r.Confirmed, Corrected(r.Corrections, r.Resolved, r.Saved), r.RatedDown)));
    }

    /// <summary>The rows are only needed for a changed food, which older runs also have when cooked or raw was answered.</summary>
    private static bool Corrected(ParseCorrection corrections, string? resolved, string? saved) => SavedParse.Corrected(corrections, SavedParse.Items(null, resolved, saved, false));
}
