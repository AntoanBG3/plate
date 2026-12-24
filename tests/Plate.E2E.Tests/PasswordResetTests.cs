using FluentAssertions;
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

    [Fact]
    public async Task Resetting_from_a_link_shows_the_email_and_signs_the_user_in()
    {
        var (email, token) = await ResetLinkAsync();
        await using var phone = await app.PhoneAsync(E2EFixture.Chromium, 390, "en-GB");
        await phone.GoAsync($"/reset/{token}");

        (await phone.Page.Locator("h1").InnerTextAsync()).Should().Be("Reset your password");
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

    /// <summary>A phone signed in as an administrator with a passkey, with the admin area unlocked.</summary>
    internal static async Task<Phone> AdminPhoneAsync(E2EFixture app)
    {
        var (email, password) = await app.App.CreateUserAsync();
        (await Plate.Web.Cli.RoleCommand.RunAsync(app.App.Services, ["role", "grant", "dev", "--email", email], new StringWriter())).Should().Be(0);
        var phone = await app.PhoneAsync(E2EFixture.Chromium, 390);
        await phone.SignInAsync(email, password);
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
        return phone;
    }

    [Fact]
    public async Task Admin_users_creates_and_revokes_a_reset_link_on_a_phone()
    {
        var (targetEmail, _) = await app.App.CreateUserAsync();
        await using var phone = await AdminPhoneAsync(app);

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
