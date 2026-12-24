using System.Net;
using System.Text.RegularExpressions;
using FluentAssertions;
using Plate.Core.Domain;
using Plate.Web.Cli;
using Plate.Web.Features.Admin;
using Plate.Web.Features.Feedback;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Plate.Web.Tests;

/// <summary>Admin reset-link controls and the public /reset/{token} page (SPEC 9 and 12).</summary>
public partial class ResetPageTests(PostgresFixture fixture) : IDisposable, IClassFixture<PostgresFixture>
{
    private const string NewPassword = "a brand new passphrase";

    // Test clients share one IP, so raise the reset limit except in the dedicated rate-limit test.
    private readonly AppFactory app = new(fixture, settings: new Dictionary<string, string?> { ["RateLimits:ResetPerWindow"] = "1000" });

    public void Dispose() => app.Dispose();

    private static async Task<HttpResponseMessage> PostAdminAsync(HttpClient client, string path)
    {
        var fields = new Dictionary<string, string> { ["__RequestVerificationToken"] = await AppFactory.TokenAsync(client, "/admin/users") };
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(fields) };
        request.Headers.Referrer = new Uri("https://localhost/admin/users");
        return await client.SendAsync(request);
    }

    private async Task<(string UserId, string Email, string Password)> CreateUserAsync()
    {
        var (email, password) = await app.CreateUserAsync();
        await using var db = fixture.CreateContext(null);
        var id = await db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync();
        return (id, email, password);
    }

    private async Task<string> ResetTokenAsync(string userId)
    {
        using var scope = app.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<PasswordResetAdmin>().CreateAsync(null, userId, default)).Token;
    }

    private static async Task<HttpResponseMessage> PostResetAsync(HttpClient client, string token, string password = NewPassword, string query = "")
    {
        var path = $"/reset/{token}{query}";
        var fields = new Dictionary<string, string>
        {
            ["password"] = password,
            ["__RequestVerificationToken"] = await AppFactory.TokenAsync(client, path),
        };
        return await client.PostAsync(path, new FormUrlEncodedContent(fields));
    }

    [Fact]
    public async Task Admin_users_creates_a_reset_link_once_and_can_revoke_it()
    {
        var admin = await AdminTests.UnlockedDevAsync(app);
        var (userId, email, _) = await CreateUserAsync();

        var response = await PostAdminAsync(admin, $"/admin/users/{userId}/reset-link");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        var link = LinkPattern().Match(html).Value;
        link.Should().StartWith("https://localhost/reset/");
        html.Should().Contain("data-module=\"invite-link\"").And.Contain(email);

        var again = WebUtility.HtmlDecode(await admin.GetStringAsync($"/admin/users?q={email}"));
        var token = link["https://localhost/reset/".Length..];
        again.Should().NotContain(token).And.Contain("reset link until").And.Contain("Revoke");

        var resetPage = WebUtility.HtmlDecode(await app.NewClient().GetStringAsync(new Uri(link).PathAndQuery));
        resetPage.Should().Contain(email).And.Contain("name=\"password\"");

        await using var db = fixture.CreateContext(null);
        var resetId = await db.PasswordResets.Where(r => r.UserId == userId).Select(r => r.Id).SingleAsync();
        AppFactory.IsRedirectTo(await PostAdminAsync(admin, $"/admin/users/reset-links/{resetId}/revoke"), "/admin/users").Should().BeTrue();

        var afterRevoke = WebUtility.HtmlDecode(await app.NewClient().GetStringAsync(new Uri(link).PathAndQuery));
        afterRevoke.Should().Contain("This reset link is no longer valid.").And.NotContain("name=\"password\"");

        var audit = new StringWriter();
        await AdminCommand.RunAsync(app.Services, ["admin", "audit", "--since", "1h"], audit);
        audit.ToString().Should().Contain($"web  reset-link-create  {email}").And.Contain($"web  reset-link-revoke  {email}");
    }

    [Fact]
    public async Task Admin_users_refuses_reset_links_for_dev_accounts()
    {
        var (admin, devEmail, passkey) = await AdminTests.DevAsync(app);
        (await AdminTests.UnlockAsync(admin, passkey)).StatusCode.Should().Be(HttpStatusCode.OK);

        string devId;
        await using (var db = fixture.CreateContext(null))
        {
            devId = await db.Users.Where(u => u.Email == devEmail).Select(u => u.Id).SingleAsync();
        }

        var usersHtml = await admin.GetStringAsync($"/admin/users?q={devEmail}");
        usersHtml.Should().NotContain($"/admin/users/{devId}/reset-link");

        var refused = await PostAdminAsync(admin, $"/admin/users/{devId}/reset-link");
        AppFactory.IsRedirectTo(refused, "https://localhost/admin/users").Should().BeTrue();
        var after = WebUtility.HtmlDecode(await admin.GetStringAsync("/admin/users"));
        after.Should().Contain("Dev accounts can only be reset over SSH.");
    }

    [Fact]
    public async Task An_open_reset_link_shows_the_email_the_form_and_no_cache_or_index_headers()
    {
        var (userId, email, _) = await CreateUserAsync();
        var token = await ResetTokenAsync(userId);

        var response = await app.NewClient().GetAsync($"/reset/{token}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.GetValues("X-Robots-Tag").Should().Equal("noindex");
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        html.Should().Contain("Reset your password").And.Contain(email).And.Contain("name=\"password\"").And.Contain("autocomplete=\"new-password\"");
    }

    [Fact]
    public async Task An_unknown_or_used_token_shows_one_message_and_no_form()
    {
        var (userId, _, _) = await CreateUserAsync();
        var token = await ResetTokenAsync(userId);
        (await PostResetAsync(app.NewClient(), token)).StatusCode.Should().Be(HttpStatusCode.Redirect);

        foreach (var path in new[] { $"/reset/{token}", $"/reset/{PasswordResetRules.NewToken().Token}", "/reset/x" })
        {
            var response = await app.NewClient().GetAsync(path);
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            var html = await response.Content.ReadAsStringAsync();
            html.Should().Contain("This reset link is no longer valid. Ask Antoan for a new one.").And.NotContain("name=\"password\"");
        }
    }

    [Theory]
    [InlineData("bg-BG,bg;q=0.9,en;q=0.8", "", "Смени паролата си", "bg")]
    [InlineData("en-GB,en;q=0.9,bg;q=0.8", "", "Reset your password", "en")]
    [InlineData("en-GB", "?lang=bg", "Смени паролата си", "bg")]
    public async Task The_reset_page_follows_the_browsers_language_unless_one_is_picked(string acceptLanguage, string query, string title, string lang)
    {
        var (userId, _, _) = await CreateUserAsync();
        var token = await ResetTokenAsync(userId);
        var client = app.NewClient();
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd(acceptLanguage);

        var html = WebUtility.HtmlDecode(await client.GetStringAsync($"/reset/{token}{query}"));
        html.Should().Contain(title).And.Contain($"lang=\"{lang}\"");
    }

    [Fact]
    public async Task Resetting_signs_the_user_in_and_invalidates_the_old_password()
    {
        var (userId, email, oldPassword) = await CreateUserAsync();
        var token = await ResetTokenAsync(userId);
        var client = app.NewClient();

        var response = await PostResetAsync(client, token);

        AppFactory.IsRedirectTo(response, "/").Should().BeTrue();
        (await client.GetAsync("/today")).StatusCode.Should().Be(HttpStatusCode.OK);
        AppFactory.IsRedirectTo(await AppFactory.LoginAsync(app.NewClient(), email, oldPassword), "/").Should().BeFalse();
        AppFactory.IsRedirectTo(await AppFactory.LoginAsync(app.NewClient(), email, NewPassword), "/").Should().BeTrue();
    }

    [Fact]
    public async Task A_short_password_shows_the_localized_reason_and_leaves_the_link_open()
    {
        var (userId, email, _) = await CreateUserAsync();
        var token = await ResetTokenAsync(userId);
        var client = app.NewClient();

        var response = await PostResetAsync(client, token, password: "short", query: "?lang=bg");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        html.Should().Contain("Паролата трябва да има поне 12 символа.").And.Contain(email);

        AppFactory.IsRedirectTo(await PostResetAsync(client, token), "/").Should().BeTrue();
    }

    [Fact]
    public async Task A_signed_in_visitor_is_told_to_log_out_and_does_not_use_the_link()
    {
        var (userId, email, oldPassword) = await CreateUserAsync();
        var token = await ResetTokenAsync(userId);
        var (signedIn, _) = await app.SignedInClientAsync();

        var html = await signedIn.GetStringAsync($"/reset/{token}");
        html.Should().Contain("Log out first to use this reset link.").And.NotContain("name=\"password\"");

        var antiforgery = await AppFactory.TokenAsync(signedIn, "/settings");
        var post = await signedIn.PostAsync($"/reset/{token}", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["password"] = NewPassword,
            ["__RequestVerificationToken"] = antiforgery,
        }));
        post.StatusCode.Should().Be(HttpStatusCode.OK);
        AppFactory.IsRedirectTo(await AppFactory.LoginAsync(app.NewClient(), email, oldPassword), "/").Should().BeTrue();
        (await app.NewClient().GetStringAsync($"/reset/{token}")).Should().Contain("name=\"password\"", "the link is still open");
    }

    [Fact]
    public async Task Reset_requests_are_limited_per_address()
    {
        using var limited = new AppFactory(fixture, settings: new Dictionary<string, string?> { ["RateLimits:ResetPerWindow"] = "3" });
        var client = limited.NewClient();
        for (var i = 0; i < 3; i++)
        {
            (await client.GetAsync("/reset/x")).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        (await client.GetAsync("/reset/x")).StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task The_login_page_tells_users_how_to_get_a_reset_link()
    {
        var en = WebUtility.HtmlDecode(await app.NewClient().GetStringAsync("/account/login"));
        en.Should().Contain("Forgot your email or password? Ask Antoan for a reset link.");

        var bgClient = app.NewClient();
        bgClient.DefaultRequestHeaders.AcceptLanguage.ParseAdd("bg-BG");
        var bg = WebUtility.HtmlDecode(await bgClient.GetStringAsync("/account/login"));
        bg.Should().Contain("Забрави имейла или паролата си? Поискай линк за смяна от Антоан.");
    }

    [Theory]
    [InlineData("/reset/abc123", "/reset/{token}")]
    [InlineData("/RESET/abc123", "/reset/{token}")]
    [InlineData("/join/abc123", "/join/{token}")]
    [InlineData("/today", "/today")]
    [InlineData(null, null)]
    public void The_error_log_never_keeps_a_reset_or_invite_token(string? path, string? stored) =>
        ErrorCaptureHandler.Redact(path).Should().Be(stored);

    [GeneratedRegex(@"https://localhost/reset/[A-Za-z0-9_-]{43}")]
    private static partial Regex LinkPattern();
}
