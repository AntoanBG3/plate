using FluentAssertions;
using Plate.Core.Domain;
using Plate.Web.Features.Admin;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Plate.E2E.Tests;

/// <summary>Joining from an invite link on a phone (SPEC 9, Phase 12).</summary>
public class InviteTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    private async Task<string> InviteAsync()
    {
        await using (var db = app.Db.CreateContext(null))
        {
            // The open-invite cap is global; each test starts without invites.
            await db.Invites.ExecuteDeleteAsync();
        }

        using var scope = app.App.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<InviteAdmin>().CreateAsync(null, "Ivan from the gym", 7, default)).Token;
    }

    [Fact]
    public async Task Joining_from_a_link_in_the_phones_language_lands_on_the_setup_chat()
    {
        var token = await InviteAsync();
        await using var phone = await app.PhoneAsync(E2EFixture.Chromium, 390, "bg-BG");
        await phone.GoAsync($"/join/{token}");

        (await phone.Page.Locator("h1").InnerTextAsync()).Should().Be("Създай профила си");
        (await phone.Page.EvaluateAsync<double>("() => document.querySelector('.auth-form > .btn').getBoundingClientRect().top - document.querySelector('.auth-form > .list').getBoundingClientRect().bottom"))
            .Should().BeApproximately(20, 1, "the button stands clear of the fields");
        (await phone.Page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= document.documentElement.clientWidth"))
            .Should().BeTrue("nothing runs off the side at this width");
        foreach (var target in await phone.Page.Locator(".auth-lang a, .auth-form button").AllAsync())
        {
            (await target.BoundingBoxAsync())!.Height.Should().BeGreaterThanOrEqualTo(44, "touch targets are at least 44 px");
        }

        var email = $"{Guid.NewGuid():N}@test.local";
        await phone.Page.FillAsync("#name", "Ivan");
        await phone.Page.FillAsync("#email", email);
        await phone.Page.FillAsync("#password", "correct horse battery");
        await phone.Page.Locator(".auth-form button[type=submit]").TapAsync();
        await phone.Page.WaitForURLAsync(url => url.Contains("/welcome"));

        await using var db = app.Db.CreateContext(null);
        var id = await db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync();
        (await db.Profiles.IgnoreQueryFilters().SingleAsync(p => p.UserId == id)).Language.Should().Be(Language.Bulgarian);
        phone.ShouldHaveNoErrors();
    }
}
