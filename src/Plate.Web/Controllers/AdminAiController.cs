using System.Security.Claims;
using Plate.Core.Nutrition;
using Plate.Core.Text;
using Plate.Web.Features;
using Plate.Web.Features.Admin;
using Plate.Web.Features.Feedback;
using Plate.Web.Features.Localization;
using Plate.Web.Integrations;
using Plate.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Plate.Web.Controllers;

/// <summary>The shared OpenRouter key and AI models, and the parse evaluation, in the admin area (SPEC 12).</summary>
[Route("admin/ai")]
[Authorize(Policy = AdminPolicy.Name)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class AdminAiController(OpenRouterSettings openRouter, AiAdmin ai, ModelAccuracyReport accuracy, FeedbackAdmin feedback, UsageAdmin usage, EvalJobs evals,
    AnswerUndo undo, AdminAuditLog audit, Localizer localizer, TimeProvider time) : Controller
{
    /// <summary>The page the key is on, and where its forms lead back to.</summary>
    private const string KeyPage = "/admin/ai/key";

    [HttpGet("")]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        ViewData["List"] = await ListAsync(null, ct);
        return View();
    }

    /// <param name="open">The page that is open, by the last part of its address; null for the list alone.</param>
    private async Task<AdminList> ListAsync(string? open, CancellationToken ct)
    {
        var tasks = new List<AiTaskStatus>();
        var rates = new Dictionary<AiTask, ModelStats>();
        foreach (var task in Enum.GetValues<AiTask>())
        {
            var model = await openRouter.GetModelAsync(task, ct);
            tasks.Add(new AiTaskStatus(task, model, await openRouter.FindModelAsync(task, model, ct), await openRouter.GetEffortAsync(task, ct)));
            if ((await accuracy.ForAsync(task, ct)).GetValueOrDefault(model) is { Enough: true } stats)
            {
                rates[task] = stats;
            }
        }

        return new AdminList("_Ai", new AdminAi(new OpenRouterStatus(await openRouter.KeyStatusAsync(ct), tasks), await usage.SpendingAsync(ct), rates), open);
    }

    [HttpGet("spending")]
    public async Task<IActionResult> Spending(CancellationToken ct)
    {
        var list = await ListAsync("spending", ct);
        ViewData["List"] = list;
        // The three lists that don't overlap; the other tasks' models are in the parser's.
        var names = new Dictionary<string, string>();
        foreach (var task in new[] { AiTask.Parser, AiTask.Matcher, AiTask.Transcriber })
        {
            foreach (var model in await openRouter.ListModelsAsync(task, ct) ?? [])
            {
                names[model.Id] = model.Name;
            }
        }

        return View(new AdminSpending(((AdminAi)list.Model).Month, names));
    }

    [HttpGet("key")]
    public async Task<IActionResult> Key(CancellationToken ct)
    {
        ViewData["List"] = await ListAsync("key", ct);
        return View(await openRouter.KeyStatusAsync(ct));
    }

    [HttpPost("key")]
    [Authorize(Policy = AdminPolicy.Confirmed)]
    [EnableRateLimiting(RateLimits.Sensitive)]
    public async Task<IActionResult> SetKey(string? apiKey, CancellationToken ct)
    {
        await ai.SetKeyAsync(apiKey ?? "", ct);
        Report(await ai.TestAsync(AiTask.Parser, ct), "Key saved: food parsing works.", "Key saved, but it doesn't work yet: {0}");
        return Redirect(KeyPage);
    }

    [HttpPost("key/test")]
    [EnableRateLimiting(RateLimits.Sensitive)]
    public async Task<IActionResult> TestKey(CancellationToken ct)
    {
        Report(await ai.TestAsync(AiTask.Parser, ct), "Key tested: food parsing works.", "Key tested, but it doesn't work yet: {0}");
        return Redirect(KeyPage);
    }

    [HttpPost("key/remove")]
    [Authorize(Policy = AdminPolicy.Confirmed)]
    [EnableRateLimiting(RateLimits.Sensitive)]
    public async Task<IActionResult> RemoveKey(CancellationToken ct)
    {
        await ai.ClearKeyAsync(ct);
        TempData.Notice("Key removed from Settings.");
        return Redirect(KeyPage);
    }

    [HttpGet("model/{task}")]
    public async Task<IActionResult> Model(string task, CancellationToken ct)
    {
        if (AiTasks.FromSlug(task) is not { } t)
        {
            return NotFound();
        }

        ViewData["List"] = await ListAsync(AiTasks.Slug(t), ct);
        return View(new ModelPickerViewModel(t, await openRouter.PickerModelsAsync(t, ct), await openRouter.GetModelAsync(t, ct), await accuracy.ForAsync(t, ct),
            await openRouter.GetEffortAsync(t, ct), await openRouter.FindModelAsync(t, await openRouter.GetModelAsync(t, ct), ct),
            t == AiTask.Parser ? (await feedback.SavedParsesAsync(time.GetUtcNow().AddDays(-30), ct)).Foods : null, await accuracy.ChangesAsync(t, ct)));
    }

    /// <summary>Sets the reasoning effort for a chat task's model, then runs that task's check with it.</summary>
    [HttpPost("effort/{task}")]
    [EnableRateLimiting(RateLimits.Admin)]
    public async Task<IActionResult> SetEffort(string task, string? effort, CancellationToken ct)
    {
        if (AiTasks.FromSlug(task) is not { } t || !AiTasks.HasEffort(t))
        {
            return NotFound();
        }

        await ai.SetEffortAsync(t, effort ?? AiTasks.LowestEffort, ct);
        if (await openRouter.GetKeyAsync(ct) is null || await openRouter.GetModelAsync(t, ct) == AiTasks.Off)
        {
            TempData.Notice("Effort saved.");
        }
        else
        {
            Report(await ai.TestAsync(t, ct), "Effort saved: the model answers with it.", "Effort saved, but the model doesn't answer with it yet: {0}");
        }

        return Redirect($"/admin/ai/model/{AiTasks.Slug(t)}");
    }

    [HttpPost("model/{task}")]
    [EnableRateLimiting(RateLimits.Admin)]
    public async Task<IActionResult> SetModel(string task, string? modelId, CancellationToken ct)
    {
        if (AiTasks.FromSlug(task) is not { } t)
        {
            return NotFound();
        }

        var picked = modelId ?? "";
        var before = await ai.SetModelAsync(t, picked, ct);
        // The default picked by its own name is a change too: from then on a new default doesn't count.
        var back = before.Saved.Before == picked ? null : undo.Keep(new GivenAnswer("/admin/ai", Model: before));
        if (await openRouter.GetKeyAsync(ct) is null || (t != AiTask.Parser && modelId == AiTasks.Off))
        {
            Done("Model saved.", back);
        }
        else
        {
            var works = t switch
            {
                AiTask.Parser => "Model saved: food parsing works.",
                AiTask.Matcher => "Model saved: food matching works.",
                AiTask.Onboarding => "Model saved: the setup chat works.",
                AiTask.Weekly => "Model saved: the weekly summary works.",
                AiTask.Estimator => "Model saved: food estimates work.",
                AiTask.Transcriber => "Model saved: voice input works.",
                AiTask.Photo => "Model saved: meal photos work.",
                _ => "Model saved: label reading works.",
            };
            var error = await ai.TestAsync(t, ct);
            Done(error is null ? works : "Model saved.", back);
            if (error is not null)
            {
                Report(error, works, "It doesn't work yet: {0}");
            }
        }

        return Redirect("/admin/ai");
    }

    [HttpGet("eval")]
    public async Task<IActionResult> Eval(CancellationToken ct)
    {
        ViewData["List"] = await ListAsync("eval", ct);
        return View(new AdminEvalPage(evals.Current, await openRouter.GetModelAsync(AiTask.Parser, ct), await openRouter.GetModelAsync(AiTask.Matcher, ct),
            await openRouter.GetKeyAsync(ct) is not null, await openRouter.PickerModelsAsync(AiTask.Parser, ct) ?? [], await openRouter.PickerModelsAsync(AiTask.Matcher, ct) ?? []));
    }

    /// <summary>The progress block, polled by the Eval page while a run is going.</summary>
    [HttpGet("eval/status")]
    public IActionResult EvalStatus()
    {
        if (evals.Current is not { Running: true })
        {
            Response.Headers["HX-Refresh"] = "true"; // The run ended: the page has a Start button to enable.
        }

        return PartialView("_EvalStatus", evals.Current);
    }

    [HttpPost("eval")]
    [EnableRateLimiting(RateLimits.Admin)]
    public async Task<IActionResult> StartEval(string? since, bool flagged, int? limit, string? parser, string? matcher, CancellationToken ct)
    {
        if (await openRouter.GetKeyAsync(ct) is null)
        {
            throw new ValidationException("No OpenRouter key is set.");
        }

        // Only models OpenRouter lists for the task: a chat model for the parser, off or a decision model for the matcher.
        parser = string.IsNullOrWhiteSpace(parser) ? null : parser.Trim();
        if (parser is not null && await openRouter.FindModelAsync(AiTask.Parser, parser, ct) is null)
        {
            throw new ValidationException("That model can't parse food.");
        }

        matcher = string.IsNullOrWhiteSpace(matcher) ? null : matcher.Trim();
        if (matcher is not null && await openRouter.FindModelAsync(AiTask.Matcher, matcher, ct) is null)
        {
            throw new ValidationException("That model can't match food.");
        }

        var sinceDate = time.GetUtcNow().AddDays(-(since is "30d" ? 30 : since is "90d" ? 90 : 365));
        var request = new EvalRequest(sinceDate, flagged, Math.Clamp(limit ?? 10, 1, EvalJobs.MaxLimit), parser, matcher);
        if (!evals.TryStart(request, User.FindFirstValue(ClaimTypes.NameIdentifier)))
        {
            throw new ValidationException("An evaluation is already running.");
        }

        await audit.WriteAsync(AuditActions.Eval, null, $"limit {request.Limit}, since {since ?? "365d"}{(flagged ? ", flagged" : "")}, parser {parser ?? "current"}, matcher {matcher ?? "current"}", ct);
        return Redirect("/admin/ai/eval");
    }

    /// <summary>Says that a pick was saved, with Undo in the toast when it changed something.</summary>
    private void Done(string text, string? back)
    {
        if (back is null)
        {
            TempData.Notice(text);
        }
        else
        {
            TempData.Undo(new LocalText(text), back);
        }
    }

    private void Report(LocalText? error, string works, string fails)
    {
        if (error is null)
        {
            TempData.Notice(works);
        }
        else
        {
            // The error is a whole sentence, translated here because TempData carries plain text.
            TempData.Error(new LocalText(fails, AdminWords.OfFailure(localizer[error])));
        }
    }
}
