using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Web.Cli;
using Plate.Web.Data;
using Plate.Web.Features.Admin;
using Plate.Web.Features.Users;
using Plate.Web.Integrations;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Plate.Web.Tests;

/// <summary>The admin area (SPEC 12): who gets in, the passkey unlock, and the pages that write.</summary>
public class AdminTests(PostgresFixture fixture) : IDisposable, IClassFixture<PostgresFixture>
{
    private readonly AppFactory app = new(fixture);

    public void Dispose() => app.Dispose();

    /// <summary>A signed-in account with the Dev role and a passkey, not yet unlocked.</summary>
    internal static async Task<(HttpClient Client, string Email, SoftPasskey Passkey)> DevAsync(AppFactory app)
    {
        var (email, password) = await app.CreateUserAsync();
        (await RoleCommand.RunAsync(app.Services, ["role", "grant", "dev", "--email", email], new StringWriter())).Should().Be(0);
        var client = app.NewClient();
        await AppFactory.LoginAsync(client, email, password);
        return (client, email, await SoftPasskey.RegisterAsync(app.Services, email));
    }

    internal static async Task<HttpResponseMessage> UnlockAsync(HttpClient client, SoftPasskey passkey, bool userVerified = true)
    {
        var token = await AppFactory.TokenAsync(client, "/admin/unlock");
        var options = await PostJson(client, "/admin/unlock/options", token, null);
        options.StatusCode.Should().Be(HttpStatusCode.OK);
        var credential = passkey.Assert(await options.Content.ReadAsStringAsync(), userVerified);
        return await PostJson(client, "/admin/unlock", token, new { credential, returnUrl = "/admin/ai" });
    }

    internal static async Task<HttpClient> UnlockedDevAsync(AppFactory app)
    {
        var (client, _, passkey) = await DevAsync(app);
        (await UnlockAsync(client, passkey)).StatusCode.Should().Be(HttpStatusCode.OK);
        return client;
    }

    private static Task<HttpResponseMessage> PostJson(HttpClient client, string path, string token, object? body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.Add("RequestVerificationToken", token);
        // As a browser's fetch does; the passkey check compares it with the origin the authenticator signed.
        request.Headers.Add("Origin", "https://localhost");
        return client.SendAsync(request);
    }

    [Fact]
    public async Task The_unlock_page_names_the_passkey_and_follows_the_accounts_language()
    {
        var (client, email, _) = await DevAsync(app);
        var html = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/admin/unlock"));
        html.Should().Contain("Unlock with a passkey").And.NotContain("Face ID");

        await UseBulgarianAsync(email);
        System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/admin/unlock")).Should().Contain("Отключи с ключ за достъп").And.Contain(">Настройки<");
    }

    [Theory]
    [InlineData("/admin", "Последните 7 дни", "Заключи сега")]
    [InlineData("/admin/users", "Потребители", "Промени или изтрий")]
    [InlineData("/admin/invites", "Нова покана", "Създай линк")]
    [InlineData("/admin/exercises", "Упражнения", "Ново упражнение")]
    [InlineData("/admin/foods", "Храни", "Страница 1 от")]
    [InlineData("/admin/audit", "Журнал", "Администрация")]
    public async Task The_pages_an_administrator_works_with_follow_the_accounts_language(string path, string title, string text)
    {
        var (client, email, passkey) = await DevAsync(app);
        (await UnlockAsync(client, passkey)).StatusCode.Should().Be(HttpStatusCode.OK);
        await UseBulgarianAsync(email);
        System.Net.WebUtility.HtmlDecode(await client.GetStringAsync(path)).Should().Contain(title).And.Contain(text).And.Contain(">Покани</a>", "the links between the pages are translated too");
    }

    private async Task UseBulgarianAsync(string email)
    {
        await using var db = fixture.CreateContext(null);
        var id = await db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync();
        await db.Profiles.IgnoreQueryFilters().Where(p => p.UserId == id).ExecuteUpdateAsync(p => p.SetProperty(x => x.Language, Language.Bulgarian));
    }

    [Fact]
    public async Task Without_a_passkey_the_unlock_page_says_to_add_one()
    {
        var (email, password) = await app.CreateUserAsync();
        (await RoleCommand.RunAsync(app.Services, ["role", "grant", "dev", "--email", email], new StringWriter())).Should().Be(0);
        var client = app.NewClient();
        await AppFactory.LoginAsync(client, email, password);

        var html = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/admin/unlock"));
        html.Should().Contain("Add a passkey in Settings first").And.Contain("href=\"/settings/security\"").And.NotContain("data-module=\"passkey-unlock\"");
    }

    private async Task<List<AdminAudit>> AuditAsync()
    {
        await using var db = fixture.CreateContext(null);
        return await db.AdminAudit.OrderBy(a => a.Id).ToListAsync();
    }

    [Theory]
    [InlineData("/admin")]
    [InlineData("/admin/unlock")]
    [InlineData("/admin/ai")]
    [InlineData("/admin/feedback")]
    [InlineData("/admin/audit")]
    [InlineData("/admin/invites")]
    [InlineData("/admin/exercises")]
    [InlineData("/admin/foods")]
    public async Task Other_accounts_get_a_404_and_anonymous_visitors_the_login_page(string path)
    {
        (await app.NewClient().GetAsync(path)).Headers.Location!.AbsolutePath.Should().Be("/account/login");
        var (client, _) = await app.SignedInClientAsync();
        (await client.GetAsync(path)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_old_settings_routes_for_the_key_and_models_are_gone()
    {
        var (client, _) = await app.SignedInClientAsync();
        var token = await AppFactory.TokenAsync(client, "/settings");
        (await client.GetAsync("/settings/model/parser")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        foreach (var path in new[] { "/settings/openrouter-key", "/settings/openrouter-key/test", "/settings/openrouter-key/remove", "/settings/model/matcher" })
        {
            (await AppFactory.PostAsync(client, path, token, new() { ["apiKey"] = "sk-or-v1-0123456789abcdef0123", ["modelId"] = "off" }))
                .StatusCode.Should().BeOneOf([HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed], path);
        }

        // Settings says nothing about the AI models: only the developer manages them, in the admin area.
        var settings = await client.GetStringAsync("/settings");
        settings.Should().NotContain("AI models").And.NotContain("Food parser").And.NotContain("Label reader").And.NotContain("href=\"/admin\"");
        settings.Should().NotContain("apiKey").And.NotContain("OpenRouter, with").And.NotContain("Key ending");
    }

    [Fact]
    public async Task A_dev_account_must_unlock_with_its_own_passkey_first()
    {
        var (client, email, passkey) = await DevAsync(app);

        var locked = await client.GetAsync("/admin/feedback?status=all");
        AppFactory.IsRedirectTo(locked, "/admin/unlock?returnUrl=%2Fadmin%2Ffeedback%3Fstatus%3Dall").Should().BeTrue(locked.Headers.Location?.ToString());
        (await client.GetStringAsync("/settings")).Should().Contain("href=\"/admin\"");

        var unlocked = await UnlockAsync(client, passkey);
        unlocked.StatusCode.Should().Be(HttpStatusCode.OK, string.Join(" | ", (await AuditAsync()).Select(a => a.Detail)));
        JsonNode.Parse(await unlocked.Content.ReadAsStringAsync())!["redirect"]!.GetValue<string>().Should().Be("/admin/ai");
        var cookie = unlocked.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-gym.admin="));
        cookie.Should().Contain("path=/").And.Contain("secure").And.Contain("httponly").And.Contain("samesite=lax").And.NotContain("expires=", "it is a session cookie");

        var page = await client.GetAsync("/admin");
        page.StatusCode.Should().Be(HttpStatusCode.OK);
        page.Headers.CacheControl!.NoStore.Should().BeTrue();
        (await page.Content.ReadAsStringAsync()).Should().Contain("Lock now");

        var audit = await AuditAsync();
        audit.Should().Contain(a => a.Action == AuditActions.RoleGrant && a.Target == email && a.Via == AdminVia.Cli);
        audit.Should().Contain(a => a.Action == AuditActions.Unlock && a.UserId == passkey.UserId && a.Via == AdminVia.Web);

        var token = await AppFactory.TokenAsync(client, "/admin");
        AppFactory.IsRedirectTo(await AppFactory.PostAsync(client, "/admin/lock", token), "/settings").Should().BeTrue();
        AppFactory.IsRedirectTo(await client.GetAsync("/admin"), "/admin/unlock").Should().BeTrue("Lock now ends the unlock");
    }

    [Fact]
    public async Task Another_accounts_passkey_or_one_without_Face_ID_does_not_unlock()
    {
        var (client, _, _) = await DevAsync(app);
        var (otherEmail, _) = await app.CreateUserAsync();
        using var other = await SoftPasskey.RegisterAsync(app.Services, otherEmail);
        (await UnlockAsync(client, other)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var (client2, _, own) = await DevAsync(app);
        (await UnlockAsync(client2, own, userVerified: false)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        AppFactory.IsRedirectTo(await client2.GetAsync("/admin"), "/admin/unlock").Should().BeTrue();

        (await AuditAsync()).Count(a => a.Action == AuditActions.UnlockFailed).Should().BeGreaterThanOrEqualTo(2);
    }

    [Fact]
    public async Task Revoking_the_role_closes_the_admin_area_at_once_and_log_out_everywhere_ends_the_unlock()
    {
        var (client, email, passkey) = await DevAsync(app);
        (await UnlockAsync(client, passkey)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.GetAsync("/admin")).StatusCode.Should().Be(HttpStatusCode.OK);

        await RoleCommand.RunAsync(app.Services, ["role", "revoke", "dev", "--email", email], new StringWriter());
        (await client.GetAsync("/admin")).StatusCode.Should().Be(HttpStatusCode.NotFound, "the role is checked in the database, not only in the cookie");

        // Granted again: the unlock still belongs to this sign-in until the security stamp changes.
        await RoleCommand.RunAsync(app.Services, ["role", "grant", "dev", "--email", email], new StringWriter());
        (await client.GetAsync("/admin")).StatusCode.Should().Be(HttpStatusCode.OK);
        using (var scope = app.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            await users.UpdateSecurityStampAsync((await users.FindByEmailAsync(email))!);
        }

        AppFactory.IsRedirectTo(await client.GetAsync("/admin"), "/admin/unlock").Should().BeTrue("the unlock names the old security stamp");
    }

    [Fact]
    public void An_unlock_lasts_four_hours_at_most_and_only_for_its_account_and_stamp()
    {
        var at = new DateTimeOffset(2026, 10, 4, 12, 0, 0, TimeSpan.Zero);
        var principal = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
        [
            new(System.Security.Claims.ClaimTypes.NameIdentifier, "u1"),
            new("stamp", "s1"),
            new("unlocked_at", at.ToUnixTimeSeconds().ToString()),
        ], AdminUnlock.Scheme));

        AdminUnlock.Expires(principal, at.AddMinutes(30), "u1", "s1", at.AddMinutes(10)).Should().Be(at.AddMinutes(30));
        AdminUnlock.Expires(principal, at.AddHours(5), "u1", "s1", at.AddHours(3)).Should().Be(at.AddHours(4), "sliding never passes the hard limit");
        AdminUnlock.Expires(principal, at.AddHours(5), "u1", "s1", at.AddHours(4)).Should().BeNull();
        AdminUnlock.Expires(principal, at.AddMinutes(30), "u2", "s1", at).Should().BeNull();
        AdminUnlock.Expires(principal, at.AddMinutes(30), "u1", "s2", at).Should().BeNull();
    }

    [Fact]
    public async Task A_status_and_reply_from_the_admin_area_reach_the_reporter_and_are_audited()
    {
        var (reporter, _) = await app.SignedInClientAsync();
        var feedbackToken = await AppFactory.TokenAsync(reporter, "/feedback/new");
        var id = await FeedbackTests.IdOf(await FeedbackTests.QueuePost(reporter, "/feedback", feedbackToken, FeedbackTests.Report("Rest timer is silent <b>today</b>")));

        var admin = await UnlockedDevAsync(app);
        var page = await admin.GetStringAsync($"/admin/feedback/{id}");
        page.Should().Contain("Rest timer is silent &lt;b&gt;today&lt;/b&gt;", "user text is encoded").And.Contain("390x844");
        await using (var db = fixture.CreateContext(null))
        {
            (await db.Feedback.IgnoreQueryFilters().SingleAsync(f => f.Id == id)).Status.Should().Be(FeedbackStatus.Seen, "opening a new report marks it seen");
        }

        var token = await AppFactory.TokenAsync(admin, $"/admin/feedback/{id}");
        var saved = await AppFactory.PostAsync(admin, $"/admin/feedback/{id}/status", token, new() { ["status"] = "Fixed", ["reply"] = "Fixed, thanks!", ["version"] = "abc1234" });
        AppFactory.IsRedirectTo(saved, $"/admin/feedback/{id}?fixed=1").Should().BeTrue();

        (await reporter.GetStringAsync("/settings")).Should().Contain("count-badge");
        (await reporter.GetStringAsync("/feedback")).Should().Contain("Fixed, thanks!");
        (await AuditAsync()).Should().Contain(a => a.Action == AuditActions.Status && a.Target == $"feedback #{id}" && a.Detail == "Fixed, reply, version abc1234");

        var added = await AppFactory.PostAsync(admin, "/admin/changelog", token, new() { ["textEn"] = "The rest timer beeps again.", ["textBg"] = "Таймерът за почивка отново звъни.", ["feedbackId"] = id.ToString() });
        AppFactory.IsRedirectTo(added, "/admin/changelog").Should().BeTrue();
        await using (var db = fixture.CreateContext(null))
        {
            var entry = await db.Changelog.OrderByDescending(c => c.Id).FirstAsync();
            entry.FeedbackId.Should().Be(id);
            AppFactory.IsRedirectTo(await AppFactory.PostAsync(admin, $"/admin/changelog/{entry.Id}/remove", token), "/admin/changelog").Should().BeTrue();
            (await db.Changelog.AnyAsync(c => c.Id == entry.Id)).Should().BeFalse();
        }
    }

    [Fact]
    public async Task Screenshots_are_sandboxed_and_regression_cases_download_as_a_file()
    {
        var (reporter, _) = await app.SignedInClientAsync();
        var token = await AppFactory.TokenAsync(reporter, "/feedback/new");
        var form = new MultipartFormDataContent();
        foreach (var (k, v) in FeedbackTests.Report("See the picture"))
        {
            form.Add(new StringContent(v), k);
        }

        form.Add(new StringContent("1"), "screenshotWidth");
        form.Add(new StringContent("1"), "screenshotHeight");
        var file = new ByteArrayContent(FeedbackTests.Png);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
        form.Add(file, "screenshot", "shot");
        var request = new HttpRequestMessage(HttpMethod.Post, "/feedback") { Content = form };
        request.Headers.Add("RequestVerificationToken", token);
        request.Headers.Add("X-Gym-Queue", "1");
        request.Headers.Add("X-Gym-User", await AppFactory.QueueOwnerAsync(reporter));
        var id = await FeedbackTests.IdOf(await reporter.SendAsync(request));

        var admin = await UnlockedDevAsync(app);
        var shot = await admin.GetAsync($"/admin/feedback/{id}/screenshot");
        shot.Content.Headers.ContentType!.MediaType.Should().Be("image/png");
        shot.Headers.GetValues("Content-Security-Policy").Single().Should().StartWith("sandbox");
        (await shot.Content.ReadAsByteArrayAsync()).Should().Equal(FeedbackTests.Png);

        var export = await admin.GetAsync("/admin/parses/export?since=30d");
        export.StatusCode.Should().Be(HttpStatusCode.OK);
        export.Content.Headers.ContentDisposition!.DispositionType.Should().Be("attachment");
        (await AuditAsync()).Should().Contain(a => a.Action == AuditActions.ExportCases);
    }

    [Fact]
    public async Task The_AI_page_changes_the_shared_matcher_model_and_the_other_account_sees_it_read_only()
    {
        var admin = await UnlockedDevAsync(app);
        try
        {
            // The test app can't reach OpenRouter, so neither list loads and nothing can be picked.
            (await admin.GetStringAsync("/admin/ai/model/parser")).Should().Contain("be loaded right now");
            (await admin.GetStringAsync("/admin/ai/model/matcher")).Should().Contain("be loaded right now");
            var token = await AppFactory.TokenAsync(admin, "/admin/ai");
            var pick = await AppFactory.PostAsync(admin, "/admin/ai/model/parser", token, new() { ["modelId"] = "openai/gpt-x" });
            pick.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await AppFactory.PostAsync(admin, "/admin/ai/model/matcher", token, new() { ["modelId"] = JevFoodMatchDecider.Jev113 })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

            // With OpenRouter's lists from the stub, the matcher picker shows the live decision models.
            await using var stubbed = new AppFactory(fixture, services: s => s.AddHttpClient<OpenRouterModels>().ConfigurePrimaryHttpMessageHandler(() => new StubOpenRouter()));
            var stubAdmin = await UnlockedDevAsync(stubbed);
            var picker = await stubAdmin.GetStringAsync("/admin/ai/model/matcher");
            picker.Should().Contain("Jev 1.14").And.Contain("Jev 1.13").And.NotContain("jev-latest").And.NotContain("liquid/d1");
            var stubToken = await AppFactory.TokenAsync(stubAdmin, "/admin/ai");
            AppFactory.IsRedirectTo(await AppFactory.PostAsync(stubAdmin, "/admin/ai/model/matcher", stubToken, new() { ["modelId"] = JevFoodMatchDecider.Jev113 }), "/admin/ai")
                .Should().BeTrue();
            (await AuditAsync()).Should().Contain(a => a.Action == AuditActions.ModelSet && a.Target == "matcher" && a.Detail == $"off -> {JevFoodMatchDecider.Jev113}");

            var (other, _) = await app.SignedInClientAsync();
            (await other.GetStringAsync("/settings")).Should().NotContain("Food matcher").And.NotContain("/admin");
            (await AppFactory.PostAsync(admin, "/admin/ai/model/nonsense", token, new() { ["modelId"] = "x" })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        }
        finally
        {
            using var scope = app.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().AppSettings.Where(x => x.Name == AiTasks.SettingName(AiTask.Matcher)).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task The_CLI_sets_the_key_from_standard_input_and_lists_roles_and_the_audit()
    {
        var output = new StringWriter();
        try
        {
            (await AiCommand.RunAsync(app.Services, ["ai", "set-key"], output, new StringReader("sk-or-v1-testkey-0123456789abcd\n"))).Should().Be(1, "the test app can't reach OpenRouter, so the test after saving fails");
            output.ToString().Should().Contain("Key saved, ending abcd").And.NotContain("testkey");

            var show = new StringWriter();
            await AiCommand.RunAsync(app.Services, ["ai", "show"], show);
            show.ToString().Should().Contain("saved in the database, ending abcd").And.Contain("Parser:").And.Contain("Matcher: off");

            (await AiCommand.RunAsync(app.Services, ["ai", "set-key"], new StringWriter(), new StringReader("short\n"))).Should().Be(1);
            (await AiCommand.RunAsync(app.Services, ["ai", "clear-key"], new StringWriter())).Should().Be(0);
        }
        finally
        {
            using var scope = app.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().AppSettings.Where(x => x.Name == OpenRouterSettings.KeySettingName).ExecuteDeleteAsync();
        }

        var (email, _) = await app.CreateUserAsync();
        await RoleCommand.RunAsync(app.Services, ["role", "grant", "dev", "--email", email], new StringWriter());
        var roles = new StringWriter();
        (await RoleCommand.RunAsync(app.Services, ["role", "list"], roles)).Should().Be(0);
        roles.ToString().Should().Contain($"{email}  Dev");
        (await RoleCommand.RunAsync(app.Services, ["role", "grant", "admin", "--email", email], new StringWriter())).Should().Be(2, "Dev and Trainer are the only roles");

        var audit = new StringWriter();
        (await AdminCommand.RunAsync(app.Services, ["admin", "audit", "--since", "1h"], audit)).Should().Be(0);
        audit.ToString().Should().Contain("cli  key-set").And.Contain("cli  key-remove").And.Contain($"cli  role-grant  {email}");
    }

    [Fact]
    public async Task The_trainer_role_is_given_and_taken_from_the_users_page_and_the_CLI()
    {
        var admin = await UnlockedDevAsync(app);
        var (email, _) = await app.CreateUserAsync();
        string id;
        await using (var db = fixture.CreateContext(null))
        {
            id = await db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync();
        }

        async Task<string> RolesAsync()
        {
            var output = new StringWriter();
            (await RoleCommand.RunAsync(app.Services, ["role", "list"], output)).Should().Be(0);
            return output.ToString().Split(Environment.NewLine).Single(l => l.StartsWith(email, StringComparison.Ordinal));
        }

        async Task SetAsync(bool granted)
        {
            var token = await AppFactory.TokenAsync(admin, "/admin/users");
            var response = await AppFactory.PostAsync(admin, $"/admin/users/{id}/trainer", token, new() { ["granted"] = granted ? "true" : "false" });
            AppFactory.IsRedirectTo(response, "/admin/users").Should().BeTrue();
        }

        await SetAsync(true);
        (await RolesAsync()).Should().Be($"{email}  Trainer");
        var page = System.Net.WebUtility.HtmlDecode(await admin.GetStringAsync($"/admin/users?q={email}"));
        page.Should().Contain("· Trainer</span>").And.Contain("Remove trainer role").And.Contain($"{email} is a trainer now.");
        // Dev is named first whatever order the roles were given in: tools/demo/run.sh looks for it there.
        await RoleCommand.RunAsync(app.Services, ["role", "grant", "dev", "--email", email], new StringWriter());
        (await RolesAsync()).Should().Be($"{email}  Dev, Trainer");
        await RoleCommand.RunAsync(app.Services, ["role", "revoke", "dev", "--email", email], new StringWriter());

        await SetAsync(false);
        (await RolesAsync()).Should().Be(email);
        System.Net.WebUtility.HtmlDecode(await admin.GetStringAsync($"/admin/users?q={email}")).Should().Contain("Make trainer").And.NotContain("· Trainer</span>");

        (await RoleCommand.RunAsync(app.Services, ["role", "grant", "trainer", "--email", email], new StringWriter())).Should().Be(0);
        (await RolesAsync()).Should().Be($"{email}  Trainer");
        // Asking for what already is changes nothing and isn't recorded.
        (await RoleCommand.RunAsync(app.Services, ["role", "grant", "trainer", "--email", email], new StringWriter())).Should().Be(0);
        (await RoleCommand.RunAsync(app.Services, ["role", "revoke", "trainer", "--email", email], new StringWriter())).Should().Be(0);
        (await RolesAsync()).Should().Be(email);

        (await AuditAsync()).Where(a => a.Target == email && a.Detail == AppRoles.Trainer).Select(a => a.Action)
            .Should().Equal(AuditActions.RoleGrant, AuditActions.RoleRevoke, AuditActions.RoleGrant, AuditActions.RoleRevoke);
        (await AppFactory.PostAsync(admin, "/admin/users/nobody/trainer", await AppFactory.TokenAsync(admin, "/admin/users"), new() { ["granted"] = "true" }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task An_account_is_changed_and_deleted_from_the_users_page()
    {
        var admin = await UnlockedDevAsync(app);
        var (email, password) = await app.CreateUserAsync();
        var (taken, _) = await app.CreateUserAsync();
        await using var db = fixture.CreateContext(null);
        var id = await db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync();
        var page = $"/admin/users/{id}";
        var token = await AppFactory.TokenAsync(admin, page);
        async Task<string> RefusedAsync(string path, Dictionary<string, string> form)
        {
            var response = await AppFactory.PostAsync(admin, path, token, form);
            response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            return await response.Content.ReadAsStringAsync();
        }

        (await admin.GetStringAsync($"/admin/users?q={email}")).Should().Contain($"href=\"{page}\"").And.Contain("data-page=\"admin-users\"");
        // With the list's name the browser would take the list after saving for this same page and keep this address (nav.js).
        (await admin.GetStringAsync(page)).Should().NotContain("data-page=\"admin-users\"");
        (await RefusedAsync(page, new() { ["name"] = " ", ["email"] = email })).Should().Be("Name must be 1 to 50 characters.");
        (await RefusedAsync(page, new() { ["name"] = "New name", ["email"] = taken })).Should().Be("An account with this email already exists.");
        (await RefusedAsync(page, new() { ["name"] = "New name", ["email"] = "not an email" })).Should().Be("Enter a valid email address.");
        (await admin.GetStringAsync(page)).Should().Contain($"value=\"{email}\"").And.NotContain("New name", "a refused email leaves the name as it was too");

        var changed = "changed-" + email;
        AppFactory.IsRedirectTo(await AppFactory.PostAsync(admin, page, token, new() { ["name"] = "New name", ["email"] = changed }), "/admin/users").Should().BeTrue();
        (await admin.GetStringAsync($"/admin/users?q={changed}")).Should().Contain("New name").And.Contain(changed).And.Contain("Account saved.");
        await AppFactory.LoginAsync(app.NewClient(), changed, password);

        (await RefusedAsync($"{page}/delete", new() { ["email"] = email })).Should().Be("That isn't this account's email.");
        AppFactory.IsRedirectTo(await AppFactory.PostAsync(admin, $"{page}/delete", token, new() { ["email"] = changed }), "/admin/users").Should().BeTrue();
        (await db.Users.AnyAsync(u => u.Id == id)).Should().BeFalse();
        (await db.Profiles.IgnoreQueryFilters().AnyAsync(p => p.UserId == id)).Should().BeFalse();
        (await admin.GetAsync(page)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var audit = await AuditAsync();
        audit.Should().ContainSingle(a => a.Action == AuditActions.UserUpdate && a.Target == changed && a.Detail!.Contains(email));
        audit.Should().ContainSingle(a => a.Action == AuditActions.UserDelete && a.Detail == changed);
    }

    [Fact]
    public async Task An_email_longer_than_the_audit_column_is_saved_and_recorded_shortened()
    {
        var admin = await UnlockedDevAsync(app);
        var (email, _) = await app.CreateUserAsync();
        await using var db = fixture.CreateContext(null);
        var id = await db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync();
        var page = $"/admin/users/{id}";
        var longEmail = $"long@{string.Join('.', Enumerable.Repeat(new string('a', 30), 4))}.test";

        var saved = await AppFactory.PostAsync(admin, page, await AppFactory.TokenAsync(admin, page), new() { ["name"] = "Name", ["email"] = longEmail });

        AppFactory.IsRedirectTo(saved, "/admin/users").Should().BeTrue();
        (await db.Users.AnyAsync(u => u.Id == id && u.Email == longEmail)).Should().BeTrue();
        (await AuditAsync()).Should().ContainSingle(a => a.Action == AuditActions.UserUpdate && a.Target == longEmail.Substring(0, 99) + "…");
    }

    [Fact]
    public async Task An_email_longer_than_its_own_column_is_refused_with_a_message()
    {
        var admin = await UnlockedDevAsync(app);
        var (email, _) = await app.CreateUserAsync();
        await using var db = fixture.CreateContext(null);
        var page = $"/admin/users/{await db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync()}";
        var tooLong = new string('a', 252) + "@b.cd";

        var refused = await AppFactory.PostAsync(admin, page, await AppFactory.TokenAsync(admin, page), new() { ["name"] = "Name", ["email"] = tooLong });

        ((int)refused.StatusCode).Should().BeLessThan(500);
        (await db.Users.AnyAsync(u => u.Email == email)).Should().BeTrue("nothing has changed");
        await using var scope = app.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<UserCreator>().CreateAsync(tooLong, "Name", "a long enough password", default)).Should().Equal(UserCreator.InvalidEmail);
    }

    [Fact]
    public async Task A_Dev_account_cannot_be_changed_or_deleted_from_the_users_page()
    {
        var admin = await UnlockedDevAsync(app);
        var (_, email, _) = await DevAsync(app);
        await using var db = fixture.CreateContext(null);
        var id = await db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync();
        var token = await AppFactory.TokenAsync(admin, "/admin/users");

        (await admin.GetStringAsync($"/admin/users?q={email}")).Should().Contain(email).And.NotContain($"href=\"/admin/users/{id}\"");
        (await admin.GetAsync($"/admin/users/{id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await AppFactory.PostAsync(admin, $"/admin/users/{id}", token, new() { ["name"] = "X", ["email"] = "x@test.local" })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await AppFactory.PostAsync(admin, $"/admin/users/{id}/delete", token, new() { ["email"] = email })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await db.Users.AnyAsync(u => u.Id == id && u.Email == email)).Should().BeTrue();
    }

    [Fact]
    public async Task Admin_refresh_barcode_updates_cached_OFF_names_and_writes_audit_entry()
    {
        var off = new FakeFoodDatabase();
        const string code = "20002183";
        off.Products[code] = new ProductLookup(LookupStatus.Found,
            new ProductInfo(code, "Fiocchi di latte", "Milbona", new Per100g(98, 11.5m, 2.8m, 4.5m), 200));
        await using var app = new AppFactory(fixture, services: s => s.AddSingleton<IFoodDatabase>(off));

        using (var scope = app.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<Plate.Web.Features.Food.FoodItemService>().LookupBarcodeAsync(code, default);
        }

        off.Products[code] = new ProductLookup(LookupStatus.Found,
            new ProductInfo(code, "Cottage cheese", "Milbona", new Per100g(98, 11.5m, 2.8m, 4.5m), 200, NameBg: "Зърнесто прясно сирене"));
        var output = new StringWriter();
        (await AdminCommand.RunAsync(app.Services, ["admin", "refresh-barcode", code], output)).Should().Be(0);
        output.ToString().Should().Contain("Fiocchi di latte -> Cottage cheese / Зърнесто прясно сирене");

        var audit = new StringWriter();
        (await AdminCommand.RunAsync(app.Services, ["admin", "audit", "--since", "1h"], audit)).Should().Be(0);
        audit.ToString().Should().Contain($"cli  barcode-refresh  {code}");
    }

    [Fact]
    public async Task An_unlock_and_a_key_change_send_a_Telegram_alert_without_the_key()
    {
        var telegram = new Telegram();
        using var alerting = new AppFactory(fixture,
            settings: new Dictionary<string, string?> { ["Telegram:BotToken"] = "123:secret", ["Telegram:ChatId"] = "42", ["Telegram:BaseUrl"] = "http://telegram.test/" },
            services: s => s.AddHttpClient(Plate.Web.Features.Feedback.FeedbackNotifierWorker.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => telegram));
        var (client, email, passkey) = await DevAsync(alerting);
        (await UnlockAsync(client, passkey)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await telegram.NextAsync()).Should().Contain($"admin unlocked by {email}").And.Contain("role revoke dev");

        try
        {
            var token = await AppFactory.TokenAsync(client, "/admin/ai");
            await AppFactory.PostAsync(client, "/admin/ai/key", token, new() { ["apiKey"] = "sk-or-v1-secret-0123456789abcdef" });
            var text = await telegram.NextAsync();
            text.Should().Contain("OpenRouter key was changed from the web").And.NotContain("secret-0123");
        }
        finally
        {
            using var scope = alerting.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().AppSettings.Where(x => x.Name == OpenRouterSettings.KeySettingName).ExecuteDeleteAsync();
        }
    }

    private sealed class Telegram : HttpMessageHandler
    {
        private readonly System.Threading.Channels.Channel<string> texts = System.Threading.Channels.Channel.CreateUnbounded<string>();

        public async Task<string> NextAsync() => await texts.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!;
            await texts.Writer.WriteAsync(body["text"]!.GetValue<string>(), ct);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"ok\":true}") };
        }
    }
}
