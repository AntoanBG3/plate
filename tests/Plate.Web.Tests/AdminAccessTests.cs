using System.Net;
using System.Security.Claims;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Plate.Core.Domain;
using Plate.Web.Data;
using Plate.Web.Features.Admin;

namespace Plate.Web.Tests;

/// <summary>How long the admin area stays open, and what asks for the passkey again (SPEC 12).</summary>
public class AdminAccessTests(PostgresFixture fixture) : IDisposable, IClassFixture<PostgresFixture>
{
    // Every admin route that writes, and whether it asks for a passkey used within the last 10 minutes. A new one has to
    // be put in one of the two lists: it asks when it could take over an account or the key, or carry data away.
    private static readonly string[] Asks =
    [
        "POST admin/ai/key",
        "POST admin/ai/key/remove",
        "POST admin/invites",
        "POST admin/users/{id}",
        "POST admin/users/{id}/delete",
        "POST admin/users/{id}/reset-link",
        "GET admin/labels/{id:int}/photo/{number:int=1}",
        "GET admin/parses/export",
    ];

    private static readonly string[] DoesNotAsk =
    [
        "POST admin/ai/effort/{task}",
        "POST admin/ai/eval",
        "POST admin/ai/key/test",
        "POST admin/ai/model/{task}",
        "POST admin/changelog",
        "POST admin/changelog/{id:int}/remove",
        "POST admin/errors/{id:int}/dealt-with",
        "POST admin/errors/{id:int}/reopen",
        "POST admin/feedback/{id:int}/status",
        "POST admin/foods/{id:int}",
        "POST admin/foods/{id:int}/remove",
        "POST admin/invites/{id:int}/revoke",
        "POST admin/lock",
        "POST admin/parses/{id:int}/again",
        "POST admin/undo/{name:guid}",
        "POST admin/users/reset-links/{id:int}/revoke",
        // The unlock itself.
        "POST admin/unlock",
        "POST admin/unlock/options",
    ];

    private readonly MovableClock clock = new();
    private AppFactory? started;

    private AppFactory App => started ??= new AppFactory(fixture, services: s => s.AddSingleton<TimeProvider>(clock));

    public void Dispose() => started?.Dispose();

    [Fact]
    public void An_unlock_lasts_seven_days_from_the_passkey_at_most_and_only_for_its_account_and_stamp()
    {
        var at = new DateTimeOffset(2026, 10, 4, 12, 0, 0, TimeSpan.Zero);
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new(ClaimTypes.NameIdentifier, "u1"),
            new("stamp", "s1"),
            new("unlocked_at", at.ToUnixTimeMilliseconds().ToString()),
        ], AdminUnlock.Scheme));

        AdminUnlock.Read(principal, at.AddHours(12), "u1", "s1", at.AddHours(1)).Should().Be(new AdminUnlockState(at.AddHours(12), at));
        AdminUnlock.Read(principal, at.AddDays(8), "u1", "s1", at.AddDays(7).AddSeconds(-1))!.Expires.Should().Be(at.AddDays(7), "sliding never passes the hard limit");
        AdminUnlock.Read(principal, at.AddDays(8), "u1", "s1", at.AddDays(7)).Should().BeNull();
        AdminUnlock.Read(principal, at.AddHours(12), "u2", "s1", at).Should().BeNull();
        AdminUnlock.Read(principal, at.AddHours(12), "u1", "s2", at).Should().BeNull();

        var state = new AdminUnlockState(at.AddHours(12), at);
        state.IsConfirmed(at.AddMinutes(10).AddSeconds(-1)).Should().BeTrue();
        state.IsConfirmed(at.AddMinutes(10)).Should().BeFalse();
        state.IsConfirmed(at.AddMinutes(9), TimeSpan.FromMinutes(1)).Should().BeFalse();
    }

    [Fact]
    public async Task The_area_stays_open_12_hours_after_the_last_page()
    {
        var (client, _, passkey) = await AdminTests.DevAsync(App);
        (await AdminTests.UnlockAsync(client, passkey)).StatusCode.Should().Be(HttpStatusCode.OK);

        // A page within the first half of the 12 hours counts too.
        await OpensAsync(client, TimeSpan.FromHours(4));
        await OpensAsync(client, TimeSpan.FromHours(11.9));

        clock.Offset += TimeSpan.FromHours(12.1);
        AppFactory.IsRedirectTo(await client.GetAsync("/admin"), "/admin/unlock").Should().BeTrue("12 hours have gone by without a page");
    }

    [Fact]
    public async Task The_area_closes_7_days_after_the_passkey_however_much_it_is_used()
    {
        var (client, _, passkey) = await AdminTests.DevAsync(App);
        (await AdminTests.UnlockAsync(client, passkey)).StatusCode.Should().Be(HttpStatusCode.OK);
        for (var i = 0; i < 16; i++)
        {
            await OpensAsync(client, TimeSpan.FromHours(10));
        }

        clock.Offset += TimeSpan.FromHours(8.1);
        AppFactory.IsRedirectTo(await client.GetAsync("/admin"), "/admin/unlock").Should().BeTrue("168 hours after the passkey");
    }

    [Fact]
    public async Task A_new_password_closes_the_area()
    {
        var (email, password) = await App.CreateUserAsync();
        (await Cli.RoleCommand.RunAsync(App.Services, ["role", "grant", "dev", "--email", email], new StringWriter())).Should().Be(0);
        var client = App.NewClient();
        await AppFactory.LoginAsync(client, email, password);
        using var passkey = await SoftPasskey.RegisterAsync(App.Services, email);
        (await AdminTests.UnlockAsync(client, passkey)).StatusCode.Should().Be(HttpStatusCode.OK);

        var token = await AppFactory.TokenAsync(client, "/settings/security");
        var changed = await AppFactory.PostAsync(client, "/settings/password", token, new() { ["currentPassword"] = password, ["newPassword"] = password + "-new", ["confirmPassword"] = password + "-new" });
        AppFactory.IsRedirectTo(changed, "/settings/security").Should().BeTrue($"{changed.StatusCode} {changed.Headers.Location}");

        AppFactory.IsRedirectTo(await client.GetAsync("/admin"), "/admin/unlock").Should().BeTrue();
    }

    [Theory]
    [InlineData("/admin/lock", "/admin")]
    [InlineData("/account/logout", "/settings")]
    public async Task Locking_and_logging_out_end_the_unlock_for_good_on_every_device(string path, string from)
    {
        var (email, password) = await App.CreateUserAsync();
        (await Cli.RoleCommand.RunAsync(App.Services, ["role", "grant", "dev", "--email", email], new StringWriter())).Should().Be(0);
        using var passkey = await SoftPasskey.RegisterAsync(App.Services, email);
        async Task<HttpClient> DeviceAsync()
        {
            var device = App.NewClient();
            await AppFactory.LoginAsync(device, email, password);
            return device;
        }

        var (phone, computer) = (await DeviceAsync(), await DeviceAsync());
        var unlocked = await AdminTests.UnlockAsync(phone, passkey);
        (await AdminTests.UnlockAsync(computer, passkey)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await computer.GetAsync("/admin")).StatusCode.Should().Be(HttpStatusCode.OK);
        var cookie = unlocked.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-gym.admin=")).Split(';')[0];
        Task<HttpResponseMessage> WithCookieAsync(HttpClient device)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, "/admin");
            request.Headers.Add("Cookie", cookie);
            return device.SendAsync(request);
        }

        var signedInElsewhere = await DeviceAsync();
        (await WithCookieAsync(signedInElsewhere)).StatusCode.Should().Be(HttpStatusCode.OK, "the cookie works until the lock");

        clock.Offset += TimeSpan.FromMinutes(1);
        await AppFactory.PostAsync(phone, path, await AppFactory.TokenAsync(phone, from));

        // As when a request under way at the lock brings the cookie back.
        AppFactory.IsRedirectTo(await WithCookieAsync(await DeviceAsync()), "/admin/unlock").Should().BeTrue("the cookie is from before the lock");
        AppFactory.IsRedirectTo(await computer.GetAsync("/admin"), "/admin/unlock").Should().BeTrue();
        clock.Offset += TimeSpan.FromSeconds(1);
        (await AdminTests.UnlockAsync(computer, passkey)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await computer.GetAsync("/admin")).StatusCode.Should().Be(HttpStatusCode.OK, "a new unlock counts");
    }

    [Theory]
    [InlineData("/admin", true)]
    [InlineData("/admin?x=1", true)]
    [InlineData("/admin/labels/3?a=b", true)]
    [InlineData("/admin/unlock", false)]
    [InlineData("/admin/Unlock/?returnUrl=%2Fadmin", false)]
    [InlineData("/admin-foods", false)]
    [InlineData("/settings", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void The_unlock_goes_on_only_to_another_admin_page(string? url, bool expected) => AdminUnlock.IsPage(url).Should().Be(expected);

    [Fact]
    public void Every_admin_route_is_guarded_and_every_one_that_writes_is_in_a_list_above()
    {
        var routes = AdminRoutes();
        routes.Should().NotBeEmpty();
        foreach (var (route, policies) in routes)
        {
            policies.Should().Contain(p => p == AdminPolicy.Name || p == AdminPolicy.Unlock, $"{route} is in the admin area");
        }

        routes.Where(r => !r.Route.StartsWith("GET ")).Select(r => r.Route)
            .Should().BeEquivalentTo(Asks.Where(r => !r.StartsWith("GET ")).Concat(DoesNotAsk), "a new action has to be put in one of the lists");
        routes.Where(r => r.Policies.Contains(AdminPolicy.Confirmed)).Select(r => r.Route).Should().BeEquivalentTo(Asks);
    }

    [Fact]
    public async Task What_could_do_harm_needs_a_passkey_used_in_the_last_10_minutes()
    {
        var (client, _, passkey) = await AdminTests.DevAsync(App);
        var (targetEmail, _) = await App.CreateUserAsync();
        string targetId;
        await using (var db = fixture.CreateContext(null))
        {
            targetId = await db.Users.Where(u => u.Email == targetEmail).Select(u => u.Id).SingleAsync();
        }

        (await AdminTests.UnlockAsync(client, passkey)).StatusCode.Should().Be(HttpStatusCode.OK);
        clock.Offset += AdminUnlock.Confirmed;
        var token = await AppFactory.TokenAsync(client, "/admin/invites");

        foreach (var route in Asks)
        {
            var path = "/" + Regex.Replace(route.Split(' ')[1].Replace("{id}", targetId), @"\{[^}]+\}", "1");
            var request = new HttpRequestMessage(new HttpMethod(route.Split(' ')[0]), path);
            request.Headers.Add("RequestVerificationToken", token);
            request.Headers.Referrer = new Uri("https://localhost/admin/users");
            if (request.Method == HttpMethod.Post)
            {
                // What each would need to go through, so that only the missing passkey can stop it.
                request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["email"] = targetEmail, ["name"] = "Changed", ["days"] = "7", ["note"] = "Refused", ["apiKey"] = "sk-or-v1-refused",
                });
            }

            var response = await client.SendAsync(request);
            AppFactory.IsRedirectTo(response, "/admin/unlock?returnUrl=%2Fadmin%2Fusers").Should().BeTrue($"{route}: {response.StatusCode} {response.Headers.Location}");
        }

        await using (var db = fixture.CreateContext(null))
        {
            (await db.Users.AnyAsync(u => u.Id == targetId)).Should().BeTrue();
            (await db.Profiles.IgnoreQueryFilters().SingleAsync(p => p.UserId == targetId)).DisplayName.Should().NotBe("Changed");
            (await db.Invites.AnyAsync(i => i.Note == "Refused")).Should().BeFalse();
            (await db.PasswordResets.AnyAsync(r => r.UserId == targetId)).Should().BeFalse();
        }

        // With the passkey used again, it goes through.
        (await AdminTests.UnlockAsync(client, passkey)).StatusCode.Should().Be(HttpStatusCode.OK);
        token = await AppFactory.TokenAsync(client, "/admin/invites");
        (await AppFactory.PostAsync(client, "/admin/invites", token, new() { ["note"] = "Let in", ["days"] = "7" })).StatusCode.Should().Be(HttpStatusCode.OK);
        await using (var db = fixture.CreateContext(null))
        {
            (await db.Invites.AnyAsync(i => i.Note == "Let in")).Should().BeTrue();
            var unlocks = await db.AdminAudit.AsNoTracking().Where(a => a.UserId == passkey.UserId && a.Action == AuditActions.Unlock).OrderBy(a => a.Id).Select(a => a.Detail).ToListAsync();
            unlocks.Should().HaveCount(2);
            unlocks[1].Should().EndWith("asked again");
        }
    }

    [Fact]
    public async Task A_label_scan_shows_its_photos_after_a_passkey_and_a_button_that_asks_later_on()
    {
        var (client, _, passkey) = await AdminTests.DevAsync(App);
        var scan = new LabelScan
        {
            UserId = passkey.UserId, CreatedAt = DateTimeOffset.UtcNow, Model = "test/label", LatencyMs = 900, Reading = "{}",
            Photos = [new LabelScanPhoto { Position = 0, ContentType = "image/jpeg", Width = 10, Height = 10, Bytes = [0xFF, 0xD8, 0xFF] }],
        };
        await using (var db = fixture.CreateContext(passkey.UserId))
        {
            db.LabelScans.Add(scan);
            await db.SaveChangesAsync();
        }

        (await AdminTests.UnlockAsync(client, passkey)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.GetStringAsync($"/admin/labels/{scan.Id}")).Should().Contain($"/admin/labels/{scan.Id}/photo/1").And.NotContain("Show the photo");
        clock.Offset += AdminUnlock.Confirmed;
        (await client.GetStringAsync($"/admin/labels/{scan.Id}")).Should().Contain("Show the photo").And.NotContain("/photo/1");
    }

    [Fact]
    public async Task The_browser_is_told_when_no_passkey_is_needed()
    {
        var (client, _, passkey) = await AdminTests.DevAsync(App);
        var token = await AppFactory.TokenAsync(client, "/settings");
        async Task<HttpStatusCode> Ask(string unless) => (await AdminTests.PostJson(client, "/admin/unlock/options?unless=" + unless, token, null)).StatusCode;

        (await Ask("unlocked")).Should().Be(HttpStatusCode.OK, "the area is closed, so the answer is what to ask the passkey with");
        (await AdminTests.UnlockAsync(client, passkey)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Ask("unlocked")).Should().Be(HttpStatusCode.NoContent);
        (await Ask("confirmed")).Should().Be(HttpStatusCode.NoContent);
        (await Ask("anything")).Should().Be(HttpStatusCode.OK);

        clock.Offset += TimeSpan.FromMinutes(9.5);
        (await Ask("confirmed")).Should().Be(HttpStatusCode.OK, "too little of the 10 minutes is left to send a form");
        (await Ask("unlocked")).Should().Be(HttpStatusCode.NoContent);

        // An account without a passkey is told so rather than offered somebody else's.
        var (email, password) = await App.CreateUserAsync();
        await Cli.RoleCommand.RunAsync(App.Services, ["role", "grant", "dev", "--email", email], new StringWriter());
        var without = App.NewClient();
        await AppFactory.LoginAsync(without, email, password);
        var its = await AppFactory.TokenAsync(without, "/settings");
        (await AdminTests.PostJson(without, "/admin/unlock/options?unless=unlocked", its, null)).StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public void Every_form_and_link_to_an_action_that_asks_is_marked_for_it_and_no_other_is()
    {
        var views = Path.Combine(RepoPaths.Root, "src", "Plate.Web", "Views");
        var asks = Asks.Select(r => new Regex("^/" + Regex.Replace(r.Split(' ')[1], @"\{[^}]+\}", "[^/]+") + "$")).ToList();
        var found = 0;
        foreach (var file in Directory.EnumerateDirectories(views, "Admin*").SelectMany(Directory.EnumerateFiles))
        {
            foreach (Match tag in Regex.Matches(File.ReadAllText(file), "<(form method=\"post\"|a )[^\\n]*?(action|href)=\"(?<url>/admin[^\"?]*)[^\\n]*"))
            {
                // A link to a page isn't an action; Scan's button leads to its own page, for the photos on it.
                var isAction = tag.Value.StartsWith("<form") || tag.Value.Contains(" download");
                if (isAction)
                {
                    var marked = tag.Value.Contains("data-passkey=\"confirmed\"");
                    marked.Should().Be(asks.Any(a => a.IsMatch(tag.Groups["url"].Value)), $"{Path.GetFileName(file)}: {tag.Value}");
                    found += marked ? 1 : 0;
                }
            }
        }

        found.Should().Be(8, "the reset link has a form for the first one and one for another, and the photos have a button to their own page");
    }

    private async Task OpensAsync(HttpClient client, TimeSpan later)
    {
        clock.Offset += later;
        var page = await client.GetAsync("/admin/invites");
        page.StatusCode.Should().Be(HttpStatusCode.OK, $"after {clock.Offset}: {page.Headers.Location}");
    }

    private List<(string Route, List<string?> Policies)> AdminRoutes() =>
        App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText is { } text && (text == "admin" || text.StartsWith("admin/")))
            .SelectMany(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["ANY"]).Select(m =>
                ($"{m} {e.RoutePattern.RawText}", e.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(a => a.Policy).ToList())))
            .ToList();

    private sealed class MovableClock : TimeProvider
    {
        public TimeSpan Offset { get; set; }

        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + Offset;
    }
}
