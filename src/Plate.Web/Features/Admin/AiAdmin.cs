using Plate.Core.Text;
using Plate.Web.Features.Feedback;
using Plate.Web.Integrations;

namespace Plate.Web.Features.Admin;

/// <summary>
/// Changes to the shared OpenRouter key and AI models, for the admin area and the CLI (SPEC 12). Every change is
/// audited, and a key change also sends a Telegram alert. The key is never returned, logged or audited.
/// </summary>
public class AiAdmin(OpenRouterSettings settings, OpenRouterFoodParser parser, OpenRouterFoodMatchDecider matcher, OpenRouterOnboardingAssistant onboarding, OpenRouterWeeklySummaryWriter weekly, OpenRouterLabelReader label, OpenRouterFoodEstimator estimator, OpenRouterTranscriber transcriber, OpenRouterMealPhotoReader photo, AdminAuditLog audit, FeedbackNotifier notifier)
{
    public async Task SetKeyAsync(string key, CancellationToken ct)
    {
        await settings.SetKeyAsync(key, ct);
        await audit.WriteAsync(AuditActions.KeySet, null, null, ct);
        notifier.EnqueueText($"{Brand.Name}: the OpenRouter key was changed from {audit.Origin}.");
    }

    public async Task ClearKeyAsync(CancellationToken ct)
    {
        await settings.ClearKeyAsync(ct);
        await audit.WriteAsync(AuditActions.KeyRemove, null, null, ct);
        notifier.EnqueueText($"{Brand.Name}: the OpenRouter key was removed from {audit.Origin}.");
    }

    /// <summary>Picks a task's model and returns how it was, for <see cref="UndoModelAsync"/>.</summary>
    public async Task<ModelBefore> SetModelAsync(AiTask task, string id, CancellationToken ct)
    {
        var saved = await settings.SetModelAsync(task, id, ct);
        var before = saved.Before ?? settings.DefaultModel(task);
        await audit.WriteAsync(AuditActions.ModelSet, AiTasks.Slug(task), $"{before} -> {id}", ct);
        return new ModelBefore(task, before, id, saved);
    }

    /// <summary>Puts the setting back as it was, also when there was none; false when a model was picked since.</summary>
    public async Task<bool> UndoModelAsync(ModelBefore before, CancellationToken ct)
    {
        if (!await settings.UndoModelAsync(before.Task, before.Saved, ct))
        {
            return false;
        }

        await audit.WriteAsync(AuditActions.ModelSet, AiTasks.Slug(before.Task), $"{before.Picked} -> {before.Model}", ct);
        return true;
    }

    public async Task SetEffortAsync(AiTask task, string effort, CancellationToken ct)
    {
        var before = await settings.GetEffortAsync(task, ct) ?? AiTasks.LowestEffort;
        await settings.SetEffortAsync(task, effort, ct);
        await audit.WriteAsync(AuditActions.EffortSet, AiTasks.Slug(task), $"{before} -> {await settings.GetEffortAsync(task, ct) ?? AiTasks.LowestEffort}", ct);
    }

    /// <summary>
    /// Runs the task's own check with the current key and model, as after picking it: parses "1 banana", asks the
    /// matcher about a banana, opens a setup chat, writes a made-up week, reads the bundled label, estimates a sample
    /// pastry, transcribes the bundled recording or sends a photo. Null when it works or the task is off; otherwise why not.
    /// </summary>
    public async Task<LocalText?> TestAsync(AiTask task, CancellationToken ct)
    {
        var model = await settings.GetModelAsync(task, ct);
        // The parser has no Off in its picker; a configured "off" is a model id that fails its check.
        if (task != AiTask.Parser && model == AiTasks.Off)
        {
            return null;
        }

        if (await settings.GetKeyAsync(ct) is not { } key)
        {
            return new LocalText("No OpenRouter key is set.");
        }

        var effort = await settings.GetEffortAsync(task, ct);
        var error = task switch
        {
            AiTask.Parser => await parser.TestAsync(key, model, ct, effort),
            AiTask.Matcher => await matcher.TestAsync(key, model, ct),
            AiTask.Onboarding => await onboarding.TestAsync(key, model, ct, effort),
            AiTask.Weekly => await weekly.TestAsync(key, model, ct, effort),
            AiTask.Estimator => await estimator.TestAsync(key, model, ct, effort),
            AiTask.Transcriber => await transcriber.TestAsync(key, model, ct),
            AiTask.Photo => await photo.TestAsync(key, model, ct, effort),
            _ => await label.TestAsync(key, model, ct, effort),
        };
        await audit.WriteAsync(AuditActions.KeyTest, AiTasks.Slug(task), error is null ? "works" : "fails", ct);
        return error;
    }
}
