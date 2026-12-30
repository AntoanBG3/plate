using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Plate.Core.Domain;
using Plate.Web.Features;
using Plate.Web.Features.Admin;
using Plate.Web.Features.Diagnostics;
using Plate.Web.Features.Feedback;
using Plate.Web.Features.Localization;
using Plate.Web.Integrations;
using Plate.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Plate.Web.Controllers;

/// <summary>Reports, parse runs, errors and What's new in the admin area: the feedback CLI on the phone (SPEC 12).</summary>
[Route("admin")]
[Authorize(Policy = AdminPolicy.Name)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class AdminFeedbackController(FeedbackAdmin admin, FeedbackInbox inbox, FoodAdmin foods, SystemAdmin system, AdminAuditLog audit, AnswerUndo undo, AiAdmin ai, OpenRouterSettings openRouter, EvalJobs evals, TimeProvider time) : Controller
{
    /// <summary>The area's first page: what waits for an answer, newest first.</summary>
    [HttpGet("")]
    public async Task<IActionResult> Inbox([FromQuery] AdminInboxFilter filter, CancellationToken ct) => View(await InboxAsync(filter, ct));

    /// <summary>The list's earlier address.</summary>
    [HttpGet("feedback")]
    public IActionResult OldList() => Redirect("/admin" + Request.QueryString);

    private async Task<AdminInbox> InboxAsync(AdminInboxFilter filter, CancellationToken ct)
    {
        var content = await inbox.ReadAsync(Query(filter), ct);
        // A day with nothing to do says how the day went instead.
        var day = content.Items.Count == 0 && filter.Query.Length == 0 ? await admin.ActivityAsync(time.GetUtcNow().AddDays(-1), ct) : null;
        return new AdminInbox(filter, content, await inbox.PeopleAsync(ct), day);
    }

    private InboxFilter Query(AdminInboxFilter filter)
    {
        var status = filter.Status switch
        {
            null or InboxFilter.Waiting => InboxFilter.Waiting,
            InboxFilter.All => InboxFilter.All,
            var name => Enum.TryParse<FeedbackStatus>(name, ignoreCase: true, out var one) && Enum.IsDefined(one) ? one.ToString() : throw new NotFoundException(),
        };
        return new InboxFilter(status, Since(filter.Since ?? AdminInboxFilter.LastYear), filter.Kind, filter.Area, filter.Person, filter.Q);
    }

    [HttpGet("feedback/{id:int}")]
    public async Task<IActionResult> Report(int id, [FromQuery] AdminInboxFilter filter, CancellationToken ct)
    {
        // Among the new ones only, this one leaves the list by being opened: its place and the next one are from before that.
        var before = Query(filter).Status == nameof(FeedbackStatus.New) ? await InboxAsync(filter, ct) : null;
        await admin.MarkSeenAsync(id, ct);
        var detail = await admin.ShowAsync(id, ct) ?? throw new NotFoundException();
        ViewData["List"] = new AdminList("_Inbox", before ?? await InboxAsync(filter, ct), $"feedback/{id}");
        ViewData["FoodId"] = await foods.AttachedAsync(detail.Context, ct);
        ViewData["FoodPages"] = await FoodPagesAsync(detail.ParseRun, ct);
        return View(detail);
    }

    private async Task<IReadOnlyDictionary<int, string>> FoodPagesAsync(ParseRunDetail? run, CancellationToken ct) =>
        await foods.PagesAsync(run is null ? [] : ReportDetails.Foods(run, null).SelectMany(f => f.Foods), ct);

    /// <summary>Answers a report and goes on to the next one in the Inbox as it was filtered.</summary>
    [HttpPost("feedback/{id:int}/status")]
    [EnableRateLimiting(RateLimits.Admin)]
    public async Task<IActionResult> Status(int id, FeedbackStatus? answer, string? reply, string? version, [FromQuery] AdminInboxFilter filter, CancellationToken ct)
    {
        if (answer is not { } status || !Enum.IsDefined(status))
        {
            throw new ValidationException("Pick a status.");
        }

        // Left empty for a fix, the version is the running one.
        if (status == FeedbackStatus.Fixed && string.IsNullOrWhiteSpace(version))
        {
            version = AppVersion.Current;
        }

        var waiting = await inbox.ReadAsync(Query(filter), ct);
        var before = await admin.SetStatusAsync(id, status, reply, version, ct) ?? throw new NotFoundException();
        Offer($"{AdminWords.Of(status)}{(string.IsNullOrWhiteSpace(reply) || reply.Trim() == before.Reply ? "" : ", with your reply")}.",
            new GivenAnswer($"/admin/feedback/{id}{filter.Query}", Report: before, Reply: reply));
        if (status == FeedbackStatus.Fixed)
        {
            TempData[AdminList.FixedKey] = id;
        }

        return Next(waiting.After($"feedback/{id}", before.CreatedAt), filter);
    }

    [HttpGet("errors/{id:int}")]
    public async Task<IActionResult> Error(int id, [FromQuery] AdminInboxFilter filter, CancellationToken ct)
    {
        var error = await admin.ErrorAsync(id, ct) ?? throw new NotFoundException();
        ViewData["List"] = new AdminList("_Inbox", await InboxAsync(filter, ct), $"errors/{id}");
        var week = await admin.ErrorCountsSinceAsync([id], time.GetUtcNow().AddDays(-7), ct);
        return View(new AdminErrorPage(error, week.GetValueOrDefault(id), await admin.ErrorReportsAsync(id, ct)));
    }

    [HttpPost("errors/{id:int}/dealt-with")]
    [EnableRateLimiting(RateLimits.Admin)]
    public Task<IActionResult> DealtWith(int id, [FromQuery] AdminInboxFilter filter, CancellationToken ct) => SetErrorAsync(id, true, filter, ct);

    [HttpPost("errors/{id:int}/reopen")]
    [EnableRateLimiting(RateLimits.Admin)]
    public Task<IActionResult> Reopen(int id, [FromQuery] AdminInboxFilter filter, CancellationToken ct) => SetErrorAsync(id, false, filter, ct);

    private async Task<IActionResult> SetErrorAsync(int id, bool dealtWith, AdminInboxFilter filter, CancellationToken ct)
    {
        var waiting = await inbox.ReadAsync(Query(filter), ct);
        var error = await admin.ErrorAsync(id, ct) ?? throw new NotFoundException();
        var before = await admin.SetErrorAsync(id, dealtWith, ct) ?? throw new NotFoundException();
        var page = $"/admin/errors/{id}{filter.Query}";
        Offer(dealtWith ? "Dealt with." : "Open again.", new GivenAnswer(page, Error: before));
        return dealtWith ? Next(waiting.After($"errors/{id}", error.LastSeenAt), filter) : Redirect(page);
    }

    /// <summary>Takes back an answer or a picked model from a moment ago and returns to its page, with the reply that was typed.</summary>
    [HttpPost("undo/{name:guid}")]
    [EnableRateLimiting(RateLimits.Admin)]
    public async Task<IActionResult> Undo(Guid name, CancellationToken ct)
    {
        var given = undo.Take(name) ?? throw new NotFoundException();
        var undone = given switch
        {
            { Report: { } report } => await admin.UndoStatusAsync(report, ct),
            { Model: { } model } => await ai.UndoModelAsync(model, ct),
            _ => await admin.UndoErrorAsync(given.Error!, ct),
        };
        if (!undone)
        {
            TempData.Info(new Core.Text.LocalText("It has changed again since, so nothing was undone."));
        }
        else if (!string.IsNullOrWhiteSpace(given.Reply))
        {
            TempData[AdminList.TypedReplyKey] = given.Reply;
        }

        return Redirect(given.Url);
    }

    private void Offer(string done, GivenAnswer answer) => TempData.Undo(new Core.Text.LocalText(done), undo.Keep(answer));

    private RedirectResult Next(InboxItem? next, AdminInboxFilter filter) => Redirect($"/admin{(next is null ? "" : "/" + next.Path)}{filter.Query}");

    /// <summary>The screenshot, sandboxed: it is user content, served from the app's own origin.</summary>
    [HttpGet("feedback/{id:int}/screenshot")]
    public async Task<IActionResult> Screenshot(int id, CancellationToken ct)
    {
        var attachment = await admin.AttachmentAsync(id, ct) ?? throw new NotFoundException();
        Response.Headers.ContentSecurityPolicy = "sandbox; default-src 'none'";
        return File(attachment.Bytes, attachment.ContentType);
    }

    [HttpGet("parses")]
    public async Task<IActionResult> Parses(string? since, CancellationToken ct, bool flagged = true) =>
        View(await ParsesAsync(flagged, since, ct));

    private async Task<AdminParseList> ParsesAsync(bool flagged, string? since, CancellationToken ct)
    {
        since ??= AdminParseList.DefaultSince;
        return new AdminParseList(flagged, since, await admin.ParseRowsAsync(Since(since), flagged, AdminParseList.Most, ct));
    }

    [HttpGet("parses/{id:int}")]
    public async Task<IActionResult> Parse(int id, string? since, CancellationToken ct, bool flagged = true)
    {
        var run = await admin.ParseRunAsync(id, ct) ?? throw new NotFoundException();
        ViewData["List"] = new AdminList("_Parses", await ParsesAsync(flagged, since, ct), $"{id}");
        ViewData["FoodPages"] = await FoodPagesAsync(run, ct);
        ViewData["Again"] = CanReadAgain(run) && await openRouter.GetKeyAsync(ct) is not null ? AgainOf(run) : null;
        return View(run);
    }

    /// <summary>A typed meal that was saved: a photo isn't kept, and without what was saved there is nothing to compare with.</summary>
    private static bool CanReadAgain(ParseRunDetail run) => run is { FromPhoto: false, Saved: not null };

    private AdminAgain AgainOf(ParseRunDetail run) =>
        new(run.Id, evals.Single is { } job && job.Request.RunId == run.Id ? job : null,
            evals.Current is { Running: true } || (evals.Single is { Running: true } other && other.Request.RunId != run.Id), ReportDetails.Then(run), Request.QueryString.ToString());

    /// <summary>Reads one saved meal again with today's models, in the background. Nobody's log changes.</summary>
    [HttpPost("parses/{id:int}/again")]
    [EnableRateLimiting(RateLimits.Admin)]
    public async Task<IActionResult> ReadAgain(int id, CancellationToken ct)
    {
        var run = await admin.ParseRunAsync(id, ct);
        if (run is null || !CanReadAgain(run))
        {
            throw new NotFoundException();
        }

        if (await openRouter.GetKeyAsync(ct) is null)
        {
            throw new ValidationException("No OpenRouter key is set.");
        }

        if (!evals.TryStart(new EvalRequest(DateTimeOffset.UnixEpoch, false, 1, null, null, RunId: id), User.FindFirstValue(ClaimTypes.NameIdentifier)))
        {
            throw new ValidationException("An evaluation is already running.");
        }

        await audit.WriteAsync(AuditActions.Eval, null, $"meal #{id} again", ct);
        return Redirect($"/admin/parses/{id}{Request.QueryString}");
    }

    /// <summary>The block of the page that shows it, polled while it runs.</summary>
    [HttpGet("parses/{id:int}/again")]
    public async Task<IActionResult> Again(int id, CancellationToken ct)
    {
        var run = await admin.ParseRunAsync(id, ct);
        return run is not null && CanReadAgain(run) ? PartialView("_ParseAgain", AgainOf(run)) : throw new NotFoundException();
    }

    /// <summary>Regression cases as JSONL (SPEC 11). They hold what users typed: review them before committing any. Without what was logged after a meal, which is the account's food log.</summary>
    [HttpGet("parses/export")]
    [Authorize(Policy = AdminPolicy.Confirmed)]
    [EnableRateLimiting(RateLimits.Admin)]
    public async Task<IActionResult> Export(bool flagged, string? since, CancellationToken ct)
    {
        var cases = await admin.EvalCasesAsync(Since(since ?? "30d"), flagged, ct);
        await audit.WriteAsync(AuditActions.ExportCases, null, $"{cases.Count} cases{(flagged ? ", flagged" : "")}, since {since ?? "30d"}", ct);
        var body = new StringBuilder();
        foreach (var c in cases)
        {
            body.Append(JsonSerializer.Serialize(c with { Later = null }, FeedbackJson.Options)).Append('\n');
        }

        return File(Encoding.UTF8.GetBytes(body.ToString()), "application/x-ndjson", $"parse-corrections-{time.GetUtcNow():yyyy-MM-dd}.jsonl");
    }

    /// <summary>The errors' earlier list: they are the Inbox's, with those dealt with.</summary>
    [HttpGet("errors")]
    public IActionResult OldErrors() => Redirect(AdminInbox.ErrorsUrl);

    [HttpGet("changelog")]
    public async Task<IActionResult> Changelog(CancellationToken ct)
    {
        ViewData["List"] = await system.ListAsync("changelog", ct);
        return View(await admin.ChangelogAsync(50, ct));
    }

    [HttpPost("changelog")]
    [EnableRateLimiting(RateLimits.Admin)]
    public async Task<IActionResult> AddChangelog(string? textEn, string? textBg, int? feedbackId, string? version, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(textEn) || string.IsNullOrWhiteSpace(textBg))
        {
            throw new ValidationException("Write the line in both languages.");
        }

        try
        {
            await admin.AddChangelogAsync(textEn, textBg, feedbackId, string.IsNullOrWhiteSpace(version) ? AppVersion.Current : version, ct);
        }
        catch (InvalidOperationException)
        {
            throw new NotFoundException();
        }

        TempData.Notice(new Core.Text.LocalText("Added to What's new."));
        return Redirect("/admin/changelog");
    }

    [HttpPost("changelog/{id:int}/remove")]
    [EnableRateLimiting(RateLimits.Admin)]
    public async Task<IActionResult> RemoveChangelog(int id, CancellationToken ct)
    {
        if (!await admin.RemoveChangelogAsync(id, ct))
        {
            throw new NotFoundException();
        }

        TempData.Notice(new Core.Text.LocalText("Removed from What's new."));
        return Redirect("/admin/changelog");
    }

    /// <summary>"7d", "12h" or a date, as in the CLI; anything else means 30 days.</summary>
    private DateTimeOffset Since(string value) => TimeWindow.SinceOrDefault(value, TimeSpan.FromDays(30), time.GetUtcNow());
}
