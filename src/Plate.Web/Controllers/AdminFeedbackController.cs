using System.Text;
using System.Text.Json;
using Plate.Core.Domain;
using Plate.Web.Features;
using Plate.Web.Features.Admin;
using Plate.Web.Features.Diagnostics;
using Plate.Web.Features.Feedback;
using Plate.Web.Features.Localization;
using Plate.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Plate.Web.Controllers;

/// <summary>Reports, parse runs, errors and What's new in the admin area: the feedback CLI on the phone (SPEC 12).</summary>
[Route("admin")]
[Authorize(Policy = AdminPolicy.Name)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class AdminFeedbackController(FeedbackAdmin admin, FeedbackInbox inbox, FoodAdmin foods, AdminAuditLog audit, AnswerUndo undo, TimeProvider time) : Controller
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
        await admin.MarkSeenAsync(id, ct);
        var detail = await admin.ShowAsync(id, ct) ?? throw new NotFoundException();
        ViewData["List"] = new AdminList("_Inbox", await InboxAsync(filter, ct), $"feedback/{id}");
        ViewData["FoodId"] = await foods.AttachedAsync(detail.Context, ct);
        return View(detail);
    }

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

        var next = (await inbox.ReadAsync(Query(filter), ct)).After($"feedback/{id}");
        var before = await admin.SetStatusAsync(id, status, reply, version, ct) ?? throw new NotFoundException();
        Offer($"{AdminWords.Of(status)}{(string.IsNullOrWhiteSpace(reply) || reply.Trim() == before.Reply ? "" : ", with your reply")}.",
            new GivenAnswer($"/admin/feedback/{id}{filter.Query}", Report: before, Reply: reply));
        if (status == FeedbackStatus.Fixed)
        {
            TempData[AdminList.FixedKey] = id;
        }

        return Next(next, filter);
    }

    /// <summary>An error group, beside the Inbox or, opened from System, beside that place's list.</summary>
    [HttpGet("errors/{id:int}")]
    public async Task<IActionResult> Error(int id, string? from, [FromQuery] AdminInboxFilter filter, CancellationToken ct)
    {
        var error = await admin.ErrorAsync(id, ct) ?? throw new NotFoundException();
        var system = from == AdminErrorPage.FromSystem;
        ViewData["List"] = system ? await SystemListAsync("errors", ct) : new AdminList("_Inbox", await InboxAsync(filter, ct), $"errors/{id}");
        var week = await admin.ErrorCountsSinceAsync([id], time.GetUtcNow().AddDays(-7), ct);
        return View(new AdminErrorPage(error, week.GetValueOrDefault(id), await admin.ErrorReportsAsync(id, ct), system, filter));
    }

    [HttpPost("errors/{id:int}/dealt-with")]
    [EnableRateLimiting(RateLimits.Admin)]
    public Task<IActionResult> DealtWith(int id, string? from, [FromQuery] AdminInboxFilter filter, CancellationToken ct) => SetErrorAsync(id, true, from, filter, ct);

    [HttpPost("errors/{id:int}/reopen")]
    [EnableRateLimiting(RateLimits.Admin)]
    public Task<IActionResult> Reopen(int id, string? from, [FromQuery] AdminInboxFilter filter, CancellationToken ct) => SetErrorAsync(id, false, from, filter, ct);

    private async Task<IActionResult> SetErrorAsync(int id, bool dealtWith, string? from, AdminInboxFilter filter, CancellationToken ct)
    {
        var next = (await inbox.ReadAsync(Query(filter), ct)).After($"errors/{id}");
        var before = await admin.SetErrorAsync(id, dealtWith, ct) ?? throw new NotFoundException();
        var page = AdminErrorPage.Url(id, from == AdminErrorPage.FromSystem, filter);
        Offer(dealtWith ? "Dealt with." : "Open again.", new GivenAnswer(page, Error: before));
        return !dealtWith ? Redirect(page) : from == AdminErrorPage.FromSystem ? Redirect("/admin/errors") : Next(next, filter);
    }

    /// <summary>Takes back an answer given a moment ago and returns to its page, with the reply that was typed.</summary>
    [HttpPost("undo/{name:guid}")]
    [EnableRateLimiting(RateLimits.Admin)]
    public async Task<IActionResult> Undo(Guid name, CancellationToken ct)
    {
        var given = undo.Take(name) ?? throw new NotFoundException();
        var undone = given.Report is { } report ? await admin.UndoStatusAsync(report, ct) : await admin.UndoErrorAsync(given.Error!, ct);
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
        return new AdminParseList(flagged, since, await admin.ParseRowsAsync(Since(since), flagged, 100, ct));
    }

    [HttpGet("parses/{id:int}")]
    public async Task<IActionResult> Parse(int id, string? since, CancellationToken ct, bool flagged = true)
    {
        var run = await admin.ParseRunAsync(id, ct) ?? throw new NotFoundException();
        ViewData["List"] = new AdminList("_Parses", await ParsesAsync(flagged, since, ct), $"{id}");
        return View(run);
    }

    /// <summary>Regression cases as JSONL (SPEC 11). They hold what users typed: review them before committing any.</summary>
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
            body.Append(JsonSerializer.Serialize(c, FeedbackJson.Options)).Append('\n');
        }

        return File(Encoding.UTF8.GetBytes(body.ToString()), "application/x-ndjson", $"parse-corrections-{time.GetUtcNow():yyyy-MM-dd}.jsonl");
    }

    [HttpGet("errors")]
    public async Task<IActionResult> Errors(string? since, CancellationToken ct)
    {
        ViewData["List"] = await SystemListAsync("errors", ct);
        return View(new AdminErrorList(since ?? "7d", await admin.ErrorsAsync(Since(since ?? "7d"), ct)));
    }

    [HttpGet("changelog")]
    public async Task<IActionResult> Changelog(CancellationToken ct)
    {
        ViewData["List"] = await SystemListAsync("changelog", ct);
        return View(await admin.ChangelogAsync(50, ct));
    }

    private async Task<AdminList> SystemListAsync(string open, CancellationToken ct) =>
        new(AdminSystemReport.List, await admin.SystemAsync(HttpContext, time.GetUtcNow(), ct), open);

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
