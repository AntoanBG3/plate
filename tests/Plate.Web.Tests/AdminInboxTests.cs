using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Plate.Core.Domain;
using Plate.Web.Cli;
using Plate.Web.Features.Admin;
using Plate.Web.Features.Diagnostics;
using Plate.Web.Features.Feedback;

namespace Plate.Web.Tests;

/// <summary>What waits for an answer in the admin area, the answer with its Undo, and errors that are dealt with (SPEC 12).</summary>
public class AdminInboxTests(PostgresFixture fixture) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private readonly MovableClock clock = new();
    private AppFactory app = null!;

    public async Task InitializeAsync()
    {
        app = new AppFactory(fixture, services: s => s.AddSingleton<TimeProvider>(clock));
        // The class shares a database, and these tests are about everything that is in the list.
        await using var db = fixture.CreateContext(null);
        await db.Feedback.IgnoreQueryFilters().ExecuteDeleteAsync();
        await db.ErrorEvents.ExecuteDeleteAsync();
    }

    public async Task DisposeAsync()
    {
        await app.DisposeAsync();
    }

    private async Task<int> ReportAsync(string? message, FeedbackStatus status = FeedbackStatus.Seen, int hoursAgo = 1, Action<Feedback>? change = null)
    {
        await using var db = fixture.CreateContext(null);
        var report = new Feedback { ClientId = Guid.NewGuid(), CreatedAt = DateTimeOffset.UtcNow.AddHours(-hoursAgo), Message = message, Status = status, Area = FeedbackArea.RestTimer };
        change?.Invoke(report);
        if (report.UserId.Length == 0)
        {
            report.UserId = await fixture.CreateUserAsync();
        }

        db.Feedback.Add(report);
        await db.SaveChangesAsync();
        return report.Id;
    }

    private async Task<int> RatingAsync(string meal, FeedbackRating rating, ParseReason reasons = ParseReason.None, int hoursAgo = 1)
    {
        await using var db = fixture.CreateContext(null);
        var user = await fixture.CreateUserAsync();
        var run = new ParseRun { UserId = user, CreatedAt = DateTimeOffset.UtcNow.AddHours(-hoursAgo), Text = meal };
        db.ParseRuns.Add(run);
        await db.SaveChangesAsync();
        return await ReportAsync(null, FeedbackStatus.New, hoursAgo, f => (f.UserId, f.Source, f.Rating, f.Reasons, f.ParseRunId) = (user, FeedbackSource.ParseRating, rating, reasons, run.Id));
    }

    private async Task<int> ErrorAsync(string message, int hoursAgo = 1, string? dealtWithIn = null, string type = "TypeError")
    {
        await using var db = fixture.CreateContext(null);
        var at = DateTimeOffset.UtcNow.AddHours(-hoursAgo);
        var error = new ErrorEvent
        {
            Fingerprint = Guid.NewGuid().ToString("N")[..16], Type = type, Message = message, Path = "/food", Count = 6, FirstSeenAt = at, LastSeenAt = at, FirstVersion = "older", LastVersion = "older",
            DealtWithVersion = dealtWithIn, DealtWithAt = dealtWithIn is null ? null : at,
        };
        db.ErrorEvents.Add(error);
        await db.SaveChangesAsync();
        return error.Id;
    }

    private async Task<Feedback> FeedbackAsync(int id)
    {
        await using var db = fixture.CreateContext(null);
        return await db.Feedback.IgnoreQueryFilters().AsNoTracking().SingleAsync(f => f.Id == id);
    }

    private async Task<ErrorEvent> ErrorRowAsync(int id)
    {
        await using var db = fixture.CreateContext(null);
        return await db.ErrorEvents.AsNoTracking().SingleAsync(e => e.Id == id);
    }

    private static async Task<string> PageAsync(HttpClient client, string path) => WebUtility.HtmlDecode(await client.GetStringAsync(path));

    /// <summary>The rows in order: what waits, without the planned ones folded under it.</summary>
    private static List<string> Rows(string page) =>
        [.. Regex.Matches(page.Split("admin-planned")[0], "<a class=\"feedback-item inbox-item[^\"]*\" href=\"/admin/([^\"?]+)").Select(m => m.Groups[1].Value)];

    private static async Task<HttpResponseMessage> AnswerAsync(HttpClient admin, int id, FeedbackStatus answer, string? reply = null, string query = "") =>
        await AppFactory.PostAsync(admin, $"/admin/feedback/{id}/status{query}", await AppFactory.TokenAsync(admin, $"/admin/feedback/{id}{query}"),
            new() { ["answer"] = $"{answer}", ["reply"] = reply ?? "" });

    /// <summary>The address behind the toast's Undo on the page an answer leads to, and that page.</summary>
    private static async Task<(string Undo, string Page)> FollowAsync(HttpClient admin, HttpResponseMessage answered)
    {
        answered.StatusCode.Should().Be(HttpStatusCode.Redirect);
        var page = await PageAsync(admin, answered.Headers.Location!.ToString());
        return (Regex.Match(page, "data-undo-url=\"(/admin/undo/[0-9a-f]{32})\"").Groups[1].Value, page);
    }

    [Fact]
    public async Task The_Inbox_is_one_list_of_what_waits_with_the_planned_ones_folded_under_it()
    {
        var admin = await AdminTests.UnlockedDevAsync(app);
        var fresh = await ReportAsync("The timer is silent", FeedbackStatus.New, 1);
        var error = await ErrorAsync("x is undefined", 2);
        var rated = await RatingAsync("two eggs and toast", FeedbackRating.Down, ParseReason.WrongAmount, 3);
        var asked = await ReportAsync("It crashed", FeedbackStatus.NeedsInfo, 4);
        var back = await ErrorAsync("came again", 5, "older");
        var dealtWith = await ErrorAsync("solved", 1, "older");
        await using (var db = fixture.CreateContext(null))
        {
            await db.ErrorEvents.Where(e => e.Id == back).ExecuteUpdateAsync(e => e.SetProperty(x => x.DealtWithAt, (DateTimeOffset?)null));
        }

        var planned = await ReportAsync("Folders for templates", FeedbackStatus.Planned, 1);
        await ReportAsync("Done long ago", FeedbackStatus.Fixed);
        await ReportAsync("No", FeedbackStatus.WontFix);
        await RatingAsync("one apple", FeedbackRating.Up);

        var page = await PageAsync(admin, "/admin");
        Rows(page).Should().Equal($"feedback/{fresh}", $"errors/{error}", $"feedback/{rated}", $"feedback/{asked}", $"errors/{back}");
        page.Should().Contain("5 need you").And.Contain("Wrong amount: “two eggs and toast”").And.Contain("Came back").And.Contain("6 times");
        page.Split("admin-planned")[1].Should().Contain($"/admin/feedback/{planned}\"").And.Contain("<span class=\"row-value\">1</span>");
        page.Should().NotContain("Last 24 hours");

        Rows(await PageAsync(admin, "/admin?status=all")).Should().HaveCount(9).And.Contain($"errors/{dealtWith}").And.Contain($"feedback/{planned}");
        Rows(await PageAsync(admin, "/admin?kind=RatedUp")).Should().ContainSingle();
        (await PageAsync(admin, $"/admin/feedback/{asked}")).Should().Contain("4 of 5").And.Contain($"href=\"/admin/errors/{back}\" aria-label=\"Next\"");
        (await PageAsync(admin, $"/admin/errors/{back}")).Should().Contain("5 of 5").And.NotContain("aria-label=\"Next\"", "it is the last one");
        var later = await ReportAsync("Dark charts", FeedbackStatus.Planned, 2);
        (await PageAsync(admin, $"/admin/feedback/{planned}")).Should().Contain("1 of 2").And.Contain($"href=\"/admin/feedback/{later}\" aria-label=\"Next\"", "the planned ones are read in a row too");
    }

    [Fact]
    public async Task Among_the_new_ones_an_opened_report_keeps_its_place_and_the_way_to_the_next()
    {
        var admin = await AdminTests.UnlockedDevAsync(app);
        var first = await ReportAsync("First", FeedbackStatus.New, 1);
        var second = await ReportAsync("Second", FeedbackStatus.New, 2);

        (await PageAsync(admin, $"/admin/feedback/{first}?status=New")).Should().Contain("1 of 2").And.Contain($"href=\"/admin/feedback/{second}?status=New\" aria-label=\"Next\"");
        (await FeedbackAsync(first)).Status.Should().Be(FeedbackStatus.Seen);
        Rows(await PageAsync(admin, "/admin?status=New")).Should().Equal($"feedback/{second}");

        // An answer to the one in the middle goes on to the one the page named as the next.
        var third = await ReportAsync("Third", FeedbackStatus.New, 3);
        await ReportAsync("Newest", FeedbackStatus.New, 0);
        (await PageAsync(admin, $"/admin/feedback/{second}?status=New")).Should().Contain("2 of 3").And.Contain($"href=\"/admin/feedback/{third}?status=New\" aria-label=\"Next\"");
        (await AnswerAsync(admin, second, FeedbackStatus.Fixed, query: "?status=New")).Headers.Location!.ToString().Should().Be($"/admin/feedback/{third}?status=New");
    }

    [Fact]
    public async Task Search_and_filters_narrow_the_list_and_show_what_is_chosen()
    {
        var admin = await AdminTests.UnlockedDevAsync(app);
        var timer = await ReportAsync("The timer is 100% silent");
        var scanner = await ReportAsync("The scanner is slow", change: f => f.Area = FeedbackArea.BarcodeScanning);
        var rated = await RatingAsync("ТАРАТОР с хляб", FeedbackRating.Down);
        var error = await ErrorAsync("timer is undefined");
        var person = (await FeedbackAsync(scanner)).UserId;

        async Task<List<string>> Found(string query) => Rows(await PageAsync(admin, "/admin" + query));
        (await Found("?q=timer")).Should().BeEquivalentTo($"feedback/{timer}", $"errors/{error}");
        (await Found("?q=" + Uri.EscapeDataString("таратор"))).Should().Equal($"feedback/{rated}");
        (await Found("?q=" + Uri.EscapeDataString("0%"))).Should().Equal($"feedback/{timer}");
        (await Found("?q=" + Uri.EscapeDataString("%"))).Should().Equal($"feedback/{timer}");
        (await Found("?kind=Reports")).Should().BeEquivalentTo($"feedback/{timer}", $"feedback/{scanner}");
        (await Found("?kind=RatedDown")).Should().Equal($"feedback/{rated}");
        (await Found("?kind=Errors")).Should().Equal($"errors/{error}");
        (await Found("?area=BarcodeScanning")).Should().Equal($"feedback/{scanner}");
        (await Found($"?person={person}")).Should().Equal($"feedback/{scanner}");

        var page = await PageAsync(admin, "/admin?q=timer&kind=Errors");
        page.Should().Contain("href=\"/admin?kind=Errors\" aria-label=\"Remove “timer”\"").And.Contain("href=\"/admin?q=timer\" aria-label=\"Remove Errors\"");
        page.Should().Contain($"href=\"/admin/errors/{error}?kind=Errors&q=timer\"", "what it opens keeps the choice");
        (await admin.GetAsync("/admin?status=nonsense")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public void The_next_one_is_the_one_under_it_and_after_the_last_the_first()
    {
        var noon = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        InboxItem Item(int id) => new(null, null, new ErrorEvent { Id = id, LastSeenAt = noon.AddHours(-id) });
        var content = new InboxContent([Item(1), Item(3), Item(5)], [Item(4)]);
        string After(int id) => content.After($"errors/{id}", noon.AddHours(-id))!.Path;

        After(1).Should().Be("errors/3");
        After(3).Should().Be("errors/5");
        After(5).Should().Be("errors/1");
        After(4).Should().Be("errors/1", "a planned one isn't in line");
        After(2).Should().Be("errors/3", "one that left the list by being opened keeps its place");
        After(6).Should().Be("errors/1");
        new InboxContent([Item(1)], []).After("errors/1", noon).Should().BeNull();
    }

    [Fact]
    public async Task An_answer_opens_the_next_one_until_nothing_is_left()
    {
        var admin = await AdminTests.UnlockedDevAsync(app);
        var first = await ReportAsync("First", hoursAgo: 1);
        var error = await ErrorAsync("x is undefined", 2);
        var last = await ReportAsync("Last", hoursAgo: 3);
        var elsewhere = await ReportAsync("Another area", hoursAgo: 2, change: f => f.Area = FeedbackArea.Speed);

        (await AnswerAsync(admin, first, FeedbackStatus.Planned, query: "?area=RestTimer")).Headers.Location!.ToString()
            .Should().Be($"/admin/feedback/{last}?area=RestTimer", "the list was narrowed to one area");
        (await AnswerAsync(admin, last, FeedbackStatus.WontFix)).Headers.Location!.ToString().Should().Match(l => l == $"/admin/errors/{error}" || l == $"/admin/feedback/{elsewhere}", "after the last comes the first");
        (await AnswerAsync(admin, elsewhere, FeedbackStatus.NeedsInfo)).Headers.Location!.ToString().Should().Be($"/admin/errors/{error}");
        (await AnswerAsync(admin, elsewhere, FeedbackStatus.Fixed)).Headers.Location!.ToString().Should().Be($"/admin/errors/{error}");

        var token = await AppFactory.TokenAsync(admin, $"/admin/errors/{error}");
        var done = await AppFactory.PostAsync(admin, $"/admin/errors/{error}/dealt-with", token);
        done.Headers.Location!.ToString().Should().Be("/admin");
        (await PageAsync(admin, "/admin")).Should().Contain("Nothing needs you.").And.Contain("Last 24 hours").And.Contain("Dealt with.");

        (await FeedbackAsync(first)).Status.Should().Be(FeedbackStatus.Planned);
        (await FeedbackAsync(last)).Status.Should().Be(FeedbackStatus.WontFix);
        (await FeedbackAsync(elsewhere)).FixedInVersion.Should().Be(AppVersion.Current);
        (await AppFactory.PostAsync(admin, $"/admin/feedback/{first}/status", token, new() { ["answer"] = "42" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await FeedbackAsync(first)).Status.Should().Be(FeedbackStatus.Planned, "an unknown status changes nothing");
    }

    [Fact]
    public async Task Undo_puts_the_report_back_as_it_was_with_the_typed_reply_in_the_field()
    {
        var admin = await AdminTests.UnlockedDevAsync(app);
        var before = new DateTimeOffset(2026, 12, 1, 9, 30, 0, TimeSpan.Zero);
        var id = await ReportAsync("The timer is silent", FeedbackStatus.NeedsInfo, change: f => (f.Reply, f.StatusChangedAt) = ("Which phone?", before));

        var (undo, page) = await FollowAsync(admin, await AnswerAsync(admin, id, FeedbackStatus.Fixed, "Fixed, thanks!"));
        page.Should().Contain("Fixed, with your reply.");
        (await FeedbackAsync(id)).Should().Match<Feedback>(f => f.Status == FeedbackStatus.Fixed && f.Reply == "Fixed, thanks!");

        var token = await AppFactory.TokenAsync(admin, "/admin/system");
        var undone = await AppFactory.PostAsync(admin, undo, token);
        undone.Headers.Location!.ToString().Should().Be($"/admin/feedback/{id}");
        (await FeedbackAsync(id)).Should().Match<Feedback>(f => f.Status == FeedbackStatus.NeedsInfo && f.Reply == "Which phone?" && f.StatusChangedAt == before && f.FixedInVersion == null);
        (await PageAsync(admin, $"/admin/feedback/{id}")).Should().Contain("Fixed, thanks!</textarea>");
        (await AppFactory.PostAsync(admin, undo, token)).StatusCode.Should().Be(HttpStatusCode.NotFound, "it works once");
        await using var db = fixture.CreateContext(null);
        (await db.AdminAudit.Where(a => a.Target == $"feedback #{id}").OrderBy(a => a.Id).Select(a => a.Detail).ToListAsync())
            .Should().Equal($"Fixed, reply, version {AppVersion.Current}", "NeedsInfo (undone)");
    }

    [Fact]
    public async Task Undo_leaves_a_later_answer_alone()
    {
        var admin = await AdminTests.UnlockedDevAsync(app);
        var id = await ReportAsync("The timer is silent");
        var (undo, _) = await FollowAsync(admin, await AnswerAsync(admin, id, FeedbackStatus.Planned));
        clock.Offset += TimeSpan.FromSeconds(1);
        await AnswerAsync(admin, id, FeedbackStatus.Fixed);

        var undone = await AppFactory.PostAsync(admin, undo, await AppFactory.TokenAsync(admin, "/admin/system"));
        (await PageAsync(admin, undone.Headers.Location!.ToString())).Should().Contain("nothing was undone");
        (await FeedbackAsync(id)).Status.Should().Be(FeedbackStatus.Fixed);
    }

    [Fact]
    public async Task The_reporter_sees_a_reply_only_after_the_time_to_take_it_back()
    {
        var (reporter, email) = await app.SignedInClientAsync();
        string user;
        await using (var db = fixture.CreateContext(null))
        {
            user = await db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync();
        }

        var id = await ReportAsync("The timer is silent", change: f => f.UserId = user);
        var admin = await AdminTests.UnlockedDevAsync(app);
        await AnswerAsync(admin, id, FeedbackStatus.Planned, "Next week");

        (await reporter.GetStringAsync("/settings")).Should().NotContain("count-badge");
        (await reporter.GetStringAsync("/feedback")).Should().NotContain("Next week");
        clock.Offset += TimeSpan.FromSeconds(11);
        (await reporter.GetStringAsync("/settings")).Should().Contain("count-badge", "looking at the list a moment too early didn't mark it read");
        (await reporter.GetStringAsync("/feedback")).Should().Contain("Next week").And.Contain("is-unread");
        (await reporter.GetStringAsync("/settings")).Should().NotContain("count-badge");
    }

    [Fact]
    public async Task Fixed_offers_Whats_new_on_the_next_page_and_keeps_its_version_when_answered_again()
    {
        var admin = await AdminTests.UnlockedDevAsync(app);
        var id = await ReportAsync("The timer is silent", hoursAgo: 1);
        var next = await ReportAsync("Another", hoursAgo: 2);
        (await PageAsync(admin, $"/admin/feedback/{id}")).Should().NotContain("textEn");

        var (_, page) = await FollowAsync(admin, await AnswerAsync(admin, id, FeedbackStatus.Fixed));
        page.Should().Contain($"/admin/feedback/{id}?tell=1\"").And.Contain("Another");
        (await PageAsync(admin, $"/admin/feedback/{next}")).Should().NotContain("tell=1", "it is said once");
        (await PageAsync(admin, $"/admin/feedback/{id}?tell=1")).Should().Contain("textEn");

        await using (var db = fixture.CreateContext(null))
        {
            await db.Feedback.IgnoreQueryFilters().Where(f => f.Id == id).ExecuteUpdateAsync(f => f.SetProperty(x => x.FixedInVersion, "abc1234"));
        }

        (await PageAsync(admin, $"/admin/feedback/{id}")).Should().Contain("name=\"version\" value=\"abc1234\"");
    }

    [Fact]
    public async Task An_error_dealt_with_comes_back_only_when_a_later_version_has_it()
    {
        var admin = await AdminTests.UnlockedDevAsync(app);
        var telegram = new FeedbackNotifier(Microsoft.Extensions.Options.Options.Create(new TelegramOptions { BotToken = "t", ChatId = "1" }));
        var recorder = new ErrorRecorder(app.Services.GetRequiredService<IServiceScopeFactory>(), clock, telegram, UserScope.NoTotals, NullLogger<ErrorRecorder>.Instance);
        Task Happens(string? version) => recorder.RecordAsync(new ErrorReport(ErrorOrigin.Client, "TypeError", "x is undefined", "at y", "/food", null, null, version), default);
        await Happens(AppVersion.Current);
        int id;
        await using (var db = fixture.CreateContext(null))
        {
            id = await db.ErrorEvents.Select(e => e.Id).SingleAsync();
        }

        telegram.Queue.Reader.TryRead(out _).Should().BeTrue("a new error is told");
        var dealt = await AppFactory.PostAsync(admin, $"/admin/errors/{id}/dealt-with", await AppFactory.TokenAsync(admin, $"/admin/errors/{id}"));
        var (undo, _) = await FollowAsync(admin, dealt);
        (await ErrorRowAsync(id)).Should().Match<ErrorEvent>(e => e.State == ErrorState.DealtWith && e.DealtWithVersion == AppVersion.Current);

        // The version it was dealt with in may not have the fix yet.
        await Happens(AppVersion.Current);
        await Happens(null);
        (await ErrorRowAsync(id)).State.Should().Be(ErrorState.DealtWith);
        Rows(await PageAsync(admin, "/admin")).Should().BeEmpty();

        // A later one is running: a page kept from an older one says nothing, its own does, once.
        await using (var db = fixture.CreateContext(null))
        {
            await db.ErrorEvents.ExecuteUpdateAsync(e => e.SetProperty(x => x.DealtWithVersion, "older"));
        }

        await Happens("older");
        await Happens("even-older");
        (await ErrorRowAsync(id)).State.Should().Be(ErrorState.DealtWith);
        telegram.Queue.Reader.TryRead(out _).Should().BeFalse();
        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Task.Run(() => Happens(AppVersion.Current))));
        (await ErrorRowAsync(id)).Should().Match<ErrorEvent>(e => e.State == ErrorState.CameBack && e.Count == 10);
        telegram.Queue.Reader.TryRead(out _).Should().BeTrue("it came back");
        telegram.Queue.Reader.TryRead(out _).Should().BeFalse("and that is told once");
        Rows(await PageAsync(admin, "/admin")).Should().Equal($"errors/{id}");
        (await PageAsync(admin, $"/admin/errors/{id}")).Should().Contain("It was dealt with when older was running.");

        await AppFactory.PostAsync(admin, undo, await AppFactory.TokenAsync(admin, "/admin/system"));
        (await ErrorRowAsync(id)).State.Should().Be(ErrorState.CameBack, "the Undo of an earlier answer changes nothing");
    }

    [Fact]
    public async Task A_failure_that_comes_without_a_version_counts_as_the_running_ones()
    {
        var recorder = new ErrorRecorder(app.Services.GetRequiredService<IServiceScopeFactory>(), clock, app.Services.GetRequiredService<FeedbackNotifier>(), UserScope.NoTotals, NullLogger<ErrorRecorder>.Instance);
        var failure = new ErrorReport(ErrorOrigin.Client, "NotReadableError", "camera", null, null, null, null, null);
        await recorder.RecordAsync(failure, default);
        await using var db = fixture.CreateContext(null);
        await db.ErrorEvents.ExecuteUpdateAsync(e => e.SetProperty(x => x.DealtWithVersion, "older").SetProperty(x => x.DealtWithAt, DateTimeOffset.UtcNow));

        await recorder.RecordAsync(failure, default);

        (await db.ErrorEvents.AsNoTracking().SingleAsync()).State.Should().Be(ErrorState.CameBack);
    }

    [Fact]
    public async Task The_errors_that_are_new_in_the_running_version_are_listed_apart()
    {
        var admin = await AdminTests.UnlockedDevAsync(app);
        (await PageAsync(admin, "/admin/system")).Should().NotContain("New in this version");
        var now = DateTimeOffset.UtcNow;
        async Task<int> SeenAsync(string? first, string? last, string? dealtWithIn = null, bool dealtWith = false, DateTimeOffset? since = null, DateTimeOffset? lastSeen = null)
        {
            await using var db = fixture.CreateContext(null);
            var error = new ErrorEvent
            {
                Fingerprint = Guid.NewGuid().ToString("N")[..16], Type = "TypeError", Message = "x", FirstSeenAt = since ?? now, LastSeenAt = lastSeen ?? now, Count = 1,
                FirstVersion = first, LastVersion = last, DealtWithVersion = dealtWithIn, DealtWithAt = dealtWith ? now : null,
            };
            db.ErrorEvents.Add(error);
            await db.SaveChangesAsync();
            return error.Id;
        }

        var fresh = await SeenAsync(AppVersion.Current, AppVersion.Current);
        var back = await SeenAsync("older", AppVersion.Current, "older");
        var handled = await SeenAsync(null, null);
        await SeenAsync("older", AppVersion.Current);
        await SeenAsync("older", AppVersion.Current, AppVersion.Current, dealtWith: true);
        await SeenAsync("older", "older", "older");
        var before = AppVersion.RunningSince.ToUniversalTime().AddHours(-1);
        var handledAgain = await SeenAsync(null, null, "older", since: before);
        await SeenAsync(null, null, "older", since: before, lastSeen: before);
        await SeenAsync(null, null, since: before);
        await SeenAsync(AppVersion.Current, AppVersion.Current, AppVersion.Current, dealtWith: true);
        await ReportAsync("A report is no error");

        Rows(await PageAsync(admin, "/admin?kind=NewErrors")).Should().BeEquivalentTo($"errors/{fresh}", $"errors/{back}", $"errors/{handled}", $"errors/{handledAgain}");
        Rows(await PageAsync(admin, "/admin?kind=NewErrors&status=all")).Should().HaveCount(5, "also the one dealt with that began in this version, not the older one dealt with in it");
        Regex.Match(await PageAsync(admin, "/admin/system"), "href=\"/admin\\?kind=NewErrors\".*?</a>", RegexOptions.Singleline).Value.Should().Contain("New in this version").And.Contain("4 errors");
    }

    [Fact]
    public async Task An_error_opened_from_a_report_goes_back_there_and_can_be_opened_again_and_undone()
    {
        var admin = await AdminTests.UnlockedDevAsync(app);
        var id = await ErrorAsync("x is undefined");
        var report = await ReportAsync("I saw an error", change: f => f.ErrorEventId = id);
        var link = $"/admin/errors/{id}?from={Uri.EscapeDataString($"feedback/{report}")}";
        (await PageAsync(admin, $"/admin/feedback/{report}")).Should().Contain($"href=\"{link}\"");
        var page = await PageAsync(admin, link);
        page.Should().Contain($"class=\"topbar-back\" href=\"/admin/feedback/{report}\"").And.Contain("<span>Report</span>").And.Contain("I saw an error");
        page.Should().Contain($"<a class=\"row row-link\" href=\"/admin/feedback/{report}\">", "a link to where it was opened from is that page itself");

        // The other way round the report goes back to the error.
        var opened = $"/admin/feedback/{report}?from={Uri.EscapeDataString($"errors/{id}")}";
        (await PageAsync(admin, $"/admin/errors/{id}")).Should().Contain($"href=\"{opened}\"");
        (await PageAsync(admin, opened)).Should().Contain($"class=\"topbar-back\" href=\"/admin/errors/{id}\"").And.Contain("<span>Error</span>");
        (await PageAsync(admin, $"/admin/errors/{id}?from=https://example.com")).Should().Contain("class=\"topbar-back\" href=\"/admin\"", "only the area's own pages are gone back to");

        var token = AppFactory.Token(page, "error");
        var dealt = await AppFactory.PostAsync(admin, $"/admin/errors/{id}/dealt-with", token);
        dealt.Headers.Location!.ToString().Should().Be($"/admin/feedback/{report}", "it is next in the Inbox");
        var (undo, _) = await FollowAsync(admin, dealt);
        (await AppFactory.PostAsync(admin, undo, token)).Headers.Location!.ToString().Should().Be($"/admin/errors/{id}");
        (await ErrorRowAsync(id)).State.Should().Be(ErrorState.Open);

        await AppFactory.PostAsync(admin, $"/admin/errors/{id}/dealt-with", token);
        await AppFactory.PostAsync(admin, $"/admin/errors/{id}/reopen", token);
        (await ErrorRowAsync(id)).State.Should().Be(ErrorState.Open);
        (await admin.GetAsync("/admin/errors/999999")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await AppFactory.PostAsync(admin, "/admin/errors/999999/dealt-with", token)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_CLI_deals_with_an_error_and_the_digest_says_so()
    {
        var id = await ErrorAsync("x is undefined");
        async Task<string> Run(params string[] args)
        {
            var o = new StringWriter();
            (await FeedbackCommand.RunAsync(app.Services, ["feedback", .. args], o)).Should().Be(0);
            return o.ToString();
        }

        (await Run("digest")).Should().Contain("  open");
        (await Run("dealt-with", $"{id}")).Should().Contain($"Error #{id} is dealt with");
        (await Run("digest")).Should().Contain($"dealt with 20").And.Contain($" in {AppVersion.Current}");
        (await Run("errors", "--json")).Should().Contain("\"state\": \"DealtWith\"");
        await Run("dealt-with", $"{id}", "--undo");
        (await Run("errors")).Should().Contain("  open");
        (await FeedbackCommand.RunAsync(app.Services, ["feedback", "dealt-with", "999999"], new StringWriter())).Should().Be(1);
    }

    [Fact]
    public void What_came_with_a_report_reads_as_labelled_rows()
    {
        var context = JsonNode.Parse("""
            {"page":"/food/add","version":"aea2209","userAgent":"Mozilla/5.0 (iPhone; CPU iPhone OS 26_2 like Mac OS X)","viewport":"390x844","standalone":true,"localTime":"2026-12-29T18:10:00+02:00",
             "recentErrors":[{"message":"TypeError: x","page":"/food","at":"2026-12-29T10:00:00Z"},{"message":"no page"}],
             "about":{"kind":"foodItem","name":"Айран","proteinPer100g":2.5,"brand":null,"shared":true,"sets":[{"reps":8}]}}
            """);
        ReportDetails.Device(context).Should().Be("iPhone · aea2209");
        ReportDetails.Page(context).Should().Be("/food/add");
        ReportDetails.Phone(context).Should().BeEquivalentTo(new DetailRow[]
        {
            new("Screen", "390x844"), new("Installed", "yes"), new("Their time", "29 Dec 2026, 18:10"),
            new("Browser", "Mozilla/5.0 (iPhone; CPU iPhone OS 26_2 like Mac OS X)", true), new("Recent errors", "TypeError: x (/food)\nno page", true),
        }, o => o.WithStrictOrdering());
        ReportDetails.About(context).Should().Equal(new("Name", "Айран"), new("Protein per 100 g", "2.5"), new("Brand", "none"), new("Shared", "yes"), new("Sets", "[{\"reps\":8}]", true));
        ReportDetails.Device(null).Should().BeEmpty();
        ReportDetails.Phone(JsonNode.Parse("{\"recentErrors\":\"not a list\"}")).Should().Equal(new DetailRow("Recent errors", "not a list", true));
        ReportDetails.About(null).Should().BeEmpty();
    }

    private sealed class MovableClock : TimeProvider
    {
        public TimeSpan Offset { get; set; }

        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + Offset;
    }
}
