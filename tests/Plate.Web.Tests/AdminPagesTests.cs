using System.Net;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Plate.Core.Domain;

namespace Plate.Web.Tests;

/// <summary>The admin area's five places and the list beside what is opened from it (SPEC 12).</summary>
public class AdminPagesTests(PostgresFixture fixture) : IDisposable, IClassFixture<PostgresFixture>
{
    private readonly AppFactory app = new(fixture);

    public void Dispose() => app.Dispose();

    private async Task<int> ReportAsync(string message, FeedbackStatus status = FeedbackStatus.New, FeedbackArea area = FeedbackArea.RestTimer, DateTimeOffset? at = null)
    {
        await using var db = fixture.CreateContext(null);
        var report = new Feedback
        {
            ClientId = Guid.NewGuid(), UserId = await fixture.CreateUserAsync(), CreatedAt = at ?? DateTimeOffset.UtcNow, Message = message, Status = status, Area = area,
        };
        db.Feedback.Add(report);
        await db.SaveChangesAsync();
        return report.Id;
    }

    private static async Task<string> PageAsync(HttpClient client, string path) => WebUtility.HtmlDecode(await client.GetStringAsync(path));

    [Theory]
    [InlineData("/admin/feedback", "/admin")]
    [InlineData("/admin/feedback?status=all&since=7d", "/admin?status=all&since=7d")]
    [InlineData("/admin/foods", "/admin/food")]
    [InlineData("/admin/foods?q=rye%20bread", "/admin/food?q=rye%20bread")]
    [InlineData("/admin/users", "/admin/people")]
    [InlineData("/admin/errors", "/admin?status=all&kind=Errors")]
    [InlineData("/admin/users/some-id/reset-link", "/admin/users/some-id")]
    public async Task The_earlier_addresses_lead_to_the_new_places(string from, string to)
    {
        var admin = await AdminTests.UnlockedDevAsync(app);
        (await admin.GetAsync(from)).Headers.Location!.ToString().Should().Be(to);
    }

    [Theory]
    [InlineData("/admin", "Inbox")]
    [InlineData("/admin/food", "Food")]
    [InlineData("/admin/parses", "Food")]
    [InlineData("/admin/labels", "Food")]
    [InlineData("/admin/swaps", "Food")]
    [InlineData("/admin/people", "People")]
    [InlineData("/admin/invites", "People")]
    [InlineData("/admin/ai", "AI")]
    [InlineData("/admin/ai/eval", "AI")]
    [InlineData("/admin/ai/spending", "AI")]
    [InlineData("/admin/ai/key", "AI")]
    [InlineData("/admin/system", "System")]
    [InlineData("/admin/changelog", "System")]
    [InlineData("/admin/usage", "System")]
    [InlineData("/admin/services", "System")]
    [InlineData("/admin/audit", "System")]
    public async Task Every_page_shows_the_five_tabs_with_its_place_chosen(string path, string place)
    {
        var page = await PageAsync(await AdminTests.UnlockedDevAsync(app), path);
        var tabs = Regex.Matches(page, "<a class=\"mode-tab[^\"]*\" href=\"(?<url>[^\"]+)\"(?<current> aria-current=\"page\")?><span>(?<name>\\w+)");
        tabs.Select(t => t.Groups["url"].Value).Should().Equal("/admin", "/admin/food", "/admin/people", "/admin/ai", "/admin/system");
        tabs.Single(t => t.Groups["current"].Success).Groups["name"].Value.Should().Be(place);
        Regex.Count(page, "<h1").Should().Be(1);
    }

    [Fact]
    public async Task A_report_stands_beside_the_list_it_was_opened_from_with_its_filters()
    {
        var admin = await AdminTests.UnlockedDevAsync(app);
        var opened = await ReportAsync("The timer is silent", FeedbackStatus.Planned);
        var beside = await ReportAsync("The timer is loud", FeedbackStatus.Planned);
        var other = await ReportAsync("The scanner is slow", FeedbackStatus.Planned, FeedbackArea.BarcodeScanning);
        const string query = "?status=Planned&area=RestTimer";

        var list = await PageAsync(admin, "/admin" + query);
        list.Should().Contain($"href=\"/admin/feedback/{opened}{query}\"").And.Contain($"href=\"/admin/feedback/{beside}{query}\"").And.NotContain($"/admin/feedback/{other}");
        list.Should().Contain("Rest timer").And.NotContain(">RestTimer<");

        var report = await PageAsync(admin, $"/admin/feedback/{opened}{query}");
        report.Should().Contain($"href=\"/admin/feedback/{beside}{query}\"").And.NotContain($"/admin/feedback/{other}");
        report.Should().Contain($"class=\"topbar-back\" href=\"/admin{query}\"", "Back leads to the list as it was");
        Regex.Match(report, "<a class=\"[^\"]*is-open\" href=\"([^\"]+)\" aria-current=\"true\"").Groups[1].Value.Should().Be($"/admin/feedback/{opened}{query}");
    }

    [Fact]
    public async Task The_Inbox_has_a_dot_until_every_new_report_is_opened_and_every_error_dealt_with()
    {
        var admin = await AdminTests.UnlockedDevAsync(app);
        await using (var db = fixture.CreateContext(null))
        {
            await db.Feedback.IgnoreQueryFilters().ExecuteUpdateAsync(f => f.SetProperty(x => x.Status, FeedbackStatus.Seen));
        }

        (await PageAsync(admin, "/admin/ai")).Should().NotContain("admin-new");
        var id = await ReportAsync("New one");
        (await PageAsync(admin, "/admin/ai")).Should().Contain("admin-new").And.Contain("something new");
        await PageAsync(admin, $"/admin/feedback/{id}");
        (await PageAsync(admin, "/admin/ai")).Should().NotContain("admin-new");

        await using (var db = fixture.CreateContext(null))
        {
            db.ErrorEvents.Add(new ErrorEvent { Fingerprint = "dot", Type = "TypeError", FirstSeenAt = DateTimeOffset.UtcNow, LastSeenAt = DateTimeOffset.UtcNow, Count = 1 });
            await db.SaveChangesAsync();
            (await PageAsync(admin, "/admin/ai")).Should().Contain("admin-new", "an error waits too");
            await db.ErrorEvents.ExecuteUpdateAsync(e => e.SetProperty(x => x.DealtWithAt, DateTimeOffset.UtcNow));
        }

        (await PageAsync(admin, "/admin/ai")).Should().NotContain("admin-new");
    }

    [Fact]
    public async Task Times_are_in_the_accounts_own_zone()
    {
        var (admin, email, passkey) = await AdminTests.DevAsync(app);
        (await AdminTests.UnlockAsync(admin, passkey)).EnsureSuccessStatusCode();
        await using (var db = fixture.CreateContext(null))
        {
            var id = await db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync();
            await db.Profiles.IgnoreQueryFilters().Where(p => p.UserId == id).ExecuteUpdateAsync(p => p.SetProperty(x => x.TimeZoneId, "Asia/Tokyo"));
        }

        var report = await ReportAsync("Late at night", FeedbackStatus.Planned, at: new DateTimeOffset(2026, 3, 4, 20, 15, 0, TimeSpan.Zero));
        (await PageAsync(admin, $"/admin/feedback/{report}")).Should().Contain("<time datetime=\"2026-03-04T20:15:00Z\">5 Mar 2026, 05:15</time>");
    }
}
