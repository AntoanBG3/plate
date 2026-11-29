using FluentAssertions;
using Plate.Core.Domain;
using Plate.Web.Features.Admin;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Plate.E2E.Tests;

/// <summary>Resetting a password from a one-time reset link on a phone (SPEC 9 and 12).</summary>
public class PasswordResetTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    private async Task<(string Email, string Token)> ResetLinkAsync()
    {
        var (email, _) = await app.App.CreateUserAsync();
        string userId;
        await using (var db = app.Db.CreateContext(null))
        {
            userId = await db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync();
        }

        using var scope = app.App.Services.CreateScope();
        var (_, token, _) = await scope.ServiceProvider.GetRequiredService<PasswordResetAdmin>().CreateAsync(null, userId, default);
        return (email, token);
    }

    [Theory]
    [InlineData(E2EFixture.Chromium, 390, "en-GB", "Reset your password")]
    [InlineData(E2EFixture.Chromium, 320, "bg-BG", "Смени паролата си")]
    [InlineData(E2EFixture.WebKit, 390, "bg-BG", "Смени паролата си")]
    [InlineData(E2EFixture.WebKit, 320, "en-GB", "Reset your password")]
    public async Task Resetting_from_a_link_shows_the_email_and_signs_the_user_in(string browser, int width, string locale, string title)
    {
        var (email, token) = await ResetLinkAsync();
        await using var phone = await app.PhoneAsync(browser, width, locale);
        await phone.GoAsync($"/reset/{token}");

        (await phone.Page.Locator("h1").InnerTextAsync()).Should().Be(title);
        (await phone.Page.Locator(".auth-form").InnerTextAsync()).Should().Contain(email);
        (await phone.Page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= document.documentElement.clientWidth"))
            .Should().BeTrue("nothing runs off the side at this width");
        foreach (var target in await phone.Page.Locator(".auth-lang a, .auth-form button").AllAsync())
        {
            (await target.BoundingBoxAsync())!.Height.Should().BeGreaterThanOrEqualTo(44, "touch targets are at least 44 px");
        }

        await phone.Page.FillAsync("#password", "a brand new passphrase");
        await phone.Page.Locator(".auth-form button[type=submit]").TapAsync();
        await phone.Page.WaitForURLAsync(url => url.Contains("/today"));
        phone.ShouldHaveNoErrors();
    }

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task The_language_switch_reloads_the_reset_page_in_the_other_language(string browser)
    {
        var (_, token) = await ResetLinkAsync();
        await using var phone = await app.PhoneAsync(browser);
        await phone.GoAsync($"/reset/{token}");

        await phone.NavigateByAsync(() => phone.Page.Locator(".auth-lang a[lang=bg]").TapAsync());

        (await phone.Page.Locator("h1").InnerTextAsync()).Should().Be("Смени паролата си");
        (await phone.Page.Locator(".auth-lang a[aria-current]").InnerTextAsync()).Should().Be("Български");
        phone.ShouldHaveNoErrors();
    }

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task An_invalid_link_shows_the_message_and_no_form(string browser)
    {
        await using var phone = await app.PhoneAsync(browser, 320);
        await phone.GoAsync($"/reset/{PasswordResetRules.NewToken().Token}");

        (await phone.Page.Locator(".banner").InnerTextAsync()).Should().Contain("This reset link is no longer valid.");
        (await phone.Page.Locator("form.auth-form").CountAsync()).Should().Be(0);
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task Admin_users_creates_and_revokes_a_reset_link_on_a_phone()
    {
        var (targetEmail, _) = await app.App.CreateUserAsync();
        var (devEmail, devPassword) = await app.App.CreateUserAsync();
        (await Plate.Web.Cli.RoleCommand.RunAsync(app.App.Services, ["role", "grant", "dev", "--email", devEmail], new StringWriter())).Should().Be(0);

        await using var phone = await app.PhoneAsync(E2EFixture.Chromium, 390);
        await phone.SignInAsync(devEmail, devPassword);
        var cdp = await phone.Page.Context.NewCDPSessionAsync(phone.Page);
        await cdp.SendAsync("WebAuthn.enable");
        await cdp.SendAsync("WebAuthn.addVirtualAuthenticator", new Dictionary<string, object>
        {
            ["options"] = new Dictionary<string, object>
            {
                ["protocol"] = "ctap2", ["transport"] = "internal", ["hasResidentKey"] = true,
                ["hasUserVerification"] = true, ["isUserVerified"] = true, ["automaticPresenceSimulation"] = true,
            },
        });
        await phone.GoAsync("/settings/security");
        await phone.NavigateByAsync(() => phone.Page.Locator("[data-module=passkey-add]").TapAsync());
        await phone.GoAsync("/admin/unlock");
        await phone.Page.Locator("[data-module=passkey-unlock]").TapAsync();
        await phone.Page.WaitForURLAsync(url => new Uri(url).AbsolutePath.StartsWith("/admin") && !url.Contains("/unlock"));

        await phone.GoAsync("/admin/users");
        (await phone.Page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= document.documentElement.clientWidth"))
            .Should().BeTrue("nothing runs off the side at 390 px");

        var userRow = phone.Page.Locator(".feedback-item", new() { HasText = targetEmail });
        var resetButton = userRow.Locator("button", new() { HasText = "Reset link" });
        (await resetButton.BoundingBoxAsync())!.Height.Should().BeGreaterThanOrEqualTo(44, "touch targets are at least 44 px");

        await resetButton.TapAsync();
        var sheet = phone.Page.Locator("#confirm-sheet");
        await sheet.Locator(".sheet-panel").WaitForAsync();
        await phone.AnimationsDoneAsync("#confirm-sheet .sheet-panel");
        await phone.NavigateByAsync(() => sheet.Locator("[data-confirm-yes]").TapAsync());

        var linkCard = phone.Page.Locator("[data-module=invite-link]");
        (await linkCard.Locator(".invite-link").InnerTextAsync()).Should().Contain("/reset/");
        (await phone.Page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= document.documentElement.clientWidth"))
            .Should().BeTrue("the link card does not overflow at 390 px");

        var revokeButton = phone.Page.Locator(".feedback-item", new() { HasText = targetEmail }).Locator("button", new() { HasText = "Revoke" });
        (await revokeButton.EvaluateAsync<double>("button => button.offsetHeight")).Should().BeGreaterThanOrEqualTo(44);
        await revokeButton.TapAsync();
        await sheet.Locator(".sheet-panel").WaitForAsync();
        await phone.AnimationsDoneAsync("#confirm-sheet .sheet-panel");
        await phone.NavigateByAsync(() => sheet.Locator("[data-confirm-yes]").TapAsync());

        (await phone.Page.Locator(".feedback-item", new() { HasText = targetEmail }).InnerTextAsync()).Should().NotContain("reset link until");
        phone.ShouldHaveNoErrors();
    }
}
