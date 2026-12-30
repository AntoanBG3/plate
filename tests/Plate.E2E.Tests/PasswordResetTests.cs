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
        (await phone.Page.EvaluateAsync<double>("() => document.querySelector('.auth-form > .btn').getBoundingClientRect().top - document.querySelector('.auth-form > .list').getBoundingClientRect().bottom"))
            .Should().BeApproximately(20, 1, "the button stands clear of the fields");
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

    [Fact]
    public async Task Admin_users_creates_and_revokes_a_reset_link_on_a_phone()
    {
        var (targetEmail, _) = await app.App.CreateUserAsync();
        var (devEmail, devPassword) = await app.App.CreateUserAsync();
        (await Plate.Web.Cli.RoleCommand.RunAsync(app.App.Services, ["role", "grant", "dev", "--email", devEmail], new StringWriter())).Should().Be(0);

        await using var phone = await app.PhoneAsync(E2EFixture.Chromium, 390);
        await phone.SignInAsync(devEmail, devPassword);
        await phone.AddVirtualAuthenticatorAsync();
        await phone.AddPasskeyAsync(devPassword);
        await phone.GoAsync("/admin/unlock");
        await phone.Page.WaitForURLAsync(url => new Uri(url).AbsolutePath.StartsWith("/admin") && !url.Contains("/unlock"));

        await phone.GoAsync("/admin/people");
        (await phone.Page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= document.documentElement.clientWidth"))
            .Should().BeTrue("nothing runs off the side at 390 px");

        string id;
        await using (var db = app.Db.CreateContext(null))
        {
            id = await db.Users.Where(u => u.Email == targetEmail).Select(u => u.Id).SingleAsync();
        }

        await phone.NavigateByAsync(() => phone.Page.Locator($".row-link[href='/admin/users/{id}']").TapAsync());
        (await phone.Page.Locator("main h1").IsVisibleAsync()).Should().BeTrue();
        var resetButton = phone.Page.Locator("form[action$='/reset-link'] button");
        (await resetButton.BoundingBoxAsync())!.Height.Should().BeGreaterThanOrEqualTo(44, "touch targets are at least 44 px");

        // The first one asks nothing: no other link stops working.
        await phone.NavigateByAsync(() => resetButton.TapAsync());
        var linkCard = phone.Page.Locator("[data-module=invite-link]");
        var first = await linkCard.Locator(".invite-link").InnerTextAsync();
        (await resetButton.CountAsync()).Should().Be(0, "a link just made is copied first");
        await phone.GoAsync($"/admin/users/{id}");
        await resetButton.TapAsync();
        var sheet = phone.Page.Locator("#confirm-sheet");
        await sheet.Locator(".sheet-panel").WaitForAsync();
        await phone.AnimationsDoneAsync("#confirm-sheet .sheet-panel");
        await phone.NavigateByAsync(() => sheet.Locator("[data-confirm-yes]").TapAsync());

        (await linkCard.Locator(".invite-link").InnerTextAsync()).Should().NotBe(first);
        (await linkCard.Locator(".invite-link").InnerTextAsync()).Should().Contain("/reset/");
        (await phone.Page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= document.documentElement.clientWidth"))
            .Should().BeTrue("the link card does not overflow at 390 px");

        var revokeButton = phone.Page.Locator(".admin-opened form[action$='/revoke'] button");
        (await revokeButton.EvaluateAsync<double>("button => button.offsetHeight")).Should().BeGreaterThanOrEqualTo(44);
        await revokeButton.TapAsync();
        await sheet.Locator(".sheet-panel").WaitForAsync();
        await phone.AnimationsDoneAsync("#confirm-sheet .sheet-panel");
        await phone.NavigateByAsync(() => sheet.Locator("[data-confirm-yes]").TapAsync());

        new Uri(phone.Page.Url).AbsolutePath.Should().Be($"/admin/users/{id}", "it stays with the account");
        (await phone.Page.Locator("main").InnerTextAsync()).Should().NotContain("A reset link is open").And.Contain("Make a reset link");
        phone.ShouldHaveNoErrors();
    }
}
