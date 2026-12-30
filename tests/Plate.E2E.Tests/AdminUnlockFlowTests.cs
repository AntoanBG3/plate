using System.Globalization;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Playwright;
using Plate.Web.Cli;
using Plate.Web.Features.Admin;
using Plate.Web.Tests;

namespace Plate.E2E.Tests;

/// <summary>Getting into the admin area and being asked again (SPEC 12), at the tap that needs it.</summary>
public class AdminUnlockFlowTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    // Playwright's virtual authenticator is Chromium's only, so in both browsers a passkey kept by the test answers.
    // window.__passkey says how: "ok", "cancel" for a person who closes the sheet, or "refuse" for a browser that wants a
    // tap right before it. sessionStorage sets it for the next page.
    private const string Authenticator = """
        window.__passkey = sessionStorage.passkey || "ok";
        window.PublicKeyCredential = class { static parseRequestOptionsFromJSON(json) { return json; } };
        Object.defineProperty(navigator, "credentials", { value: { get: async ({ publicKey }) => {
            if (window.__passkey === "refuse") {
                throw new DOMException("no user activation", "NotAllowedError");
            }
            if (window.__passkey === "cancel") {
                await new Promise((resolve) => setTimeout(resolve, 600));
                throw new DOMException("closed", "NotAllowedError");
            }
            const answer = JSON.parse(await window.__assert(JSON.stringify(publicKey)));
            return { toJSON: () => answer };
        } } });
        """;

    private int asked;

    [Theory]
    [InlineData(E2EFixture.Chromium, 320)]
    [InlineData(E2EFixture.Chromium, 1280)]
    [InlineData(E2EFixture.WebKit, 320)]
    [InlineData(E2EFixture.WebKit, 1280)]
    public async Task One_tap_on_Admin_in_Settings_and_the_passkey_open_the_area(string browser, int width)
    {
        await using var phone = await DevAsync(browser, width);
        await phone.GoAsync("/settings");
        await phone.NavigateByAsync(() => phone.Page.Locator("a[href='/admin']").ClickAsync(), "/admin");
        (await phone.Page.Locator("main h1").InnerTextAsync()).Should().Be("Inbox");
        phone.Navigations.Should().NotContain(url => url.Contains("/admin/unlock"), "the unlock page is skipped");
        asked.Should().Be(1);

        // Open now: the next tap goes straight in.
        await phone.GoAsync("/settings");
        await phone.NavigateByAsync(() => phone.Page.Locator("a[href='/admin']").ClickAsync(), "/admin");
        asked.Should().Be(1);
        phone.ShouldHaveNoErrors();
    }

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task What_could_do_harm_asks_again_and_goes_on_with_what_was_typed(string browser)
    {
        await using var phone = await DevAsync(browser, 390);
        await phone.GoAsync("/admin/unlock?returnUrl=%2Fadmin%2Finvites");
        await phone.Page.WaitForURLAsync("**/admin/invites");
        asked.Should().Be(1, "the unlock page asks by itself");
        await PasskeyWasUsedAsync(phone, TimeSpan.FromMinutes(20));
        await phone.GoAsync("/admin/invites");

        // Closed without the passkey, the form stays as it was.
        await phone.Page.FillAsync("#note", "Somebody new");
        await phone.Page.EvaluateAsync("window.__passkey = 'cancel'");
        await phone.TapAsync("form[action='/admin/invites'] button");
        await phone.Page.WaitForTimeoutAsync(900);
        (await phone.Page.InputValueAsync("#note")).Should().Be("Somebody new");
        new Uri(phone.Page.Url).AbsolutePath.Should().Be("/admin/invites");

        await phone.Page.EvaluateAsync("window.__passkey = 'ok'");
        await phone.NavigateByAsync(() => phone.TapAsync("form[action='/admin/invites'] button"));
        asked.Should().Be(2);
        (await phone.Page.Locator(".invite-link").InnerTextAsync()).Should().Contain("/join/");
        (await phone.Page.Locator("main").InnerTextAsync()).Should().Contain("Somebody new");
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task A_form_that_confirms_first_is_confirmed_once_and_then_asks()
    {
        var (targetEmail, _) = await app.App.CreateUserAsync();
        await using var phone = await DevAsync(E2EFixture.Chromium, 390);
        await phone.GoAsync("/admin/unlock?returnUrl=%2Fadmin%2Fpeople");
        await phone.Page.WaitForURLAsync("**/admin/people");

        string id;
        await using (var db = app.Db.CreateContext(null))
        {
            id = await db.Users.Where(u => u.Email == targetEmail).Select(u => u.Id).SingleAsync();
        }

        // With a link open already, another one asks first.
        await phone.GoAsync($"/admin/users/{id}");
        await phone.NavigateByAsync(() => phone.TapAsync("form[action$='/reset-link'] button"));
        await PasskeyWasUsedAsync(phone, TimeSpan.FromMinutes(20));
        await phone.GoAsync($"/admin/users/{id}");
        await phone.TapAsync("form[action$='/reset-link'] button");
        var sheet = phone.Page.Locator("#confirm-sheet");
        await sheet.Locator(".sheet-panel").WaitForAsync();
        await phone.AnimationsDoneAsync("#confirm-sheet .sheet-panel");
        asked.Should().Be(1, "the question comes before the passkey");
        await phone.NavigateByAsync(() => sheet.Locator("[data-confirm-yes]").TapAsync());
        asked.Should().Be(2);
        (await phone.Page.Locator(".invite-link").InnerTextAsync()).Should().Contain("/reset/");
        phone.ShouldHaveNoErrors();
    }

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task When_the_request_fails_as_it_does_behind_an_ended_Cloudflare_session_the_area_opens_as_a_page(string browser)
    {
        await using var phone = await DevAsync(browser, 390);
        await phone.GoAsync("/settings");
        // In the page rather than with a Playwright route, which WebKit's request went past (2026-12-29).
        await phone.Page.EvaluateAsync("""
            () => {
                const real = window.fetch;
                window.fetch = (url, ...rest) => String(url).startsWith("/admin/unlock/options") ? Promise.reject(new TypeError("Load failed")) : real(url, ...rest);
                sessionStorage.passkey = "cancel";
            }
            """);
        await phone.Page.Locator("a[href='/admin']").TapAsync();
        await phone.Page.WaitForURLAsync("**/admin/unlock?returnUrl=%2Fadmin");

        // That page asks by itself, and has a button for when the sheet is closed.
        await phone.SettledAsync();
        await phone.Page.EvaluateAsync("window.__passkey = 'ok'");
        await phone.Page.Locator("[data-module=passkey-unlock]:enabled").TapAsync();
        await phone.Page.WaitForURLAsync(url => new Uri(url).AbsolutePath == "/admin");
        phone.ShouldHaveNoErrors();
    }

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task A_browser_that_wants_another_tap_after_a_slow_request_gets_the_button_and_comes_back(string browser)
    {
        await using var phone = await DevAsync(browser, 390);
        await phone.GoAsync("/admin/unlock?returnUrl=%2Fadmin%2Finvites");
        await phone.Page.WaitForURLAsync("**/admin/invites");
        await PasskeyWasUsedAsync(phone, TimeSpan.FromMinutes(20));
        await phone.GoAsync("/admin/invites");
        await SlowOptionsAsync(phone);
        await phone.Page.EvaluateAsync("sessionStorage.passkey = window.__passkey = 'refuse'");

        await phone.TapAsync("form[action='/admin/invites'] button");
        await phone.Page.WaitForURLAsync("**/admin/unlock?returnUrl=%2Fadmin%2Finvites");
        await phone.SettledAsync();
        await phone.Page.EvaluateAsync("window.__passkey = 'ok'");
        await phone.Page.Locator("[data-module=passkey-unlock]:enabled").TapAsync();
        await phone.Page.WaitForURLAsync("**/admin/invites");
        phone.ShouldHaveNoErrors();
    }

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task Leaving_the_page_before_the_question_ends_it(string browser)
    {
        await using var phone = await DevAsync(browser, 390);
        await phone.GoAsync("/settings");
        await SlowOptionsAsync(phone);
        await phone.Page.Locator("a[href='/admin']").TapAsync();
        await phone.NavigateByAsync(() => phone.Page.Locator(".tabbar a[href='/train']").TapAsync(), "/train");
        await phone.Page.WaitForTimeoutAsync(1500);
        asked.Should().Be(0);
        new Uri(phone.Page.Url).AbsolutePath.Should().Be("/train");
        phone.ShouldHaveNoErrors();
    }

    /// <summary>Holds back the answer to "is a passkey needed?" for longer than a refusal by the browser takes.</summary>
    private static Task SlowOptionsAsync(Phone phone) => phone.Page.EvaluateAsync("""
        () => {
            const real = window.fetch;
            window.fetch = async (url, ...rest) => {
                if (String(url).startsWith("/admin/unlock/options")) {
                    await new Promise((resolve) => setTimeout(resolve, 1000));
                }
                return real(url, ...rest);
            };
        }
        """);

    private Task<Phone> DevAsync(string browser, int width) => DevAsync(app, browser, width, () => Interlocked.Increment(ref asked));

    /// <summary>A phone signed in with the Dev role, whose passkey answers by itself.</summary>
    internal static async Task<Phone> DevAsync(E2EFixture app, string browser, int width, Action onAsked)
    {
        var (email, password) = await app.App.CreateUserAsync();
        (await RoleCommand.RunAsync(app.App.Services, ["role", "grant", "dev", "--email", email], new StringWriter())).Should().Be(0);
        var passkey = await SoftPasskey.RegisterAsync(app.App.Services, email);
        var phone = await app.PhoneAsync(browser, width, desktop: width >= 1024);
        await phone.Context.ExposeFunctionAsync("__assert", (string options) =>
        {
            onAsked();
            return passkey.Assert(options, origin: app.BaseUrl.TrimEnd('/'));
        });
        await phone.Context.AddInitScriptAsync(Authenticator);
        await phone.SignInDirectlyAsync(email, password);
        phone.Email = email;
        return phone;
    }

    /// <summary>Makes the open unlock's passkey look used <paramref name="ago"/>, as if that time had gone by.</summary>
    private async Task PasskeyWasUsedAsync(Phone phone, TimeSpan ago)
    {
        var options = app.App.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(AdminUnlock.Scheme);
        var cookie = (await phone.Context.CookiesAsync()).Single(c => c.Name == options.Cookie.Name);
        var ticket = options.TicketDataFormat.Unprotect(cookie.Value)!;
        var identity = new ClaimsIdentity(ticket.Principal.Claims.Where(c => c.Type != "unlocked_at"), AdminUnlock.Scheme);
        identity.AddClaim(new("unlocked_at", (DateTimeOffset.UtcNow - ago).ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)));
        var older = options.TicketDataFormat.Protect(new AuthenticationTicket(new ClaimsPrincipal(identity), ticket.Properties, AdminUnlock.Scheme));
        await phone.Context.AddCookiesAsync([new() { Name = cookie.Name, Value = older, Domain = cookie.Domain, Path = cookie.Path, Expires = cookie.Expires, HttpOnly = true, SameSite = SameSiteAttribute.Lax }]);
    }
}
