using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace Plate.E2E.Tests;

/// <summary>Sign-in, setup and Settings forms (Phase 11).</summary>
public class AccountTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    [Fact]
    public async Task A_wrong_password_keeps_the_email_and_puts_the_cursor_in_the_password()
    {
        var (email, _) = await app.App.CreateUserAsync();
        await using var phone = await app.PhoneAsync(E2EFixture.Chromium);
        await phone.GoAsync("/account/login");
        await phone.Page.FillAsync("#email", email);
        await phone.Page.FillAsync("#password", "not the password");
        await phone.Page.ClickAsync("button[type=submit]");
        await phone.Page.Locator(".banner.is-error").WaitForAsync();

        (await phone.Page.InputValueAsync("#email")).Should().Be(email);
        // Focus can land a frame after the error shows (WebKit under load); it must land on the password.
        await phone.Page.WaitForFunctionAsync("() => document.activeElement && document.activeElement.id === 'password'", null, new() { Timeout = 5000 });
    }

    [Fact]
    public async Task Setup_starts_on_maintain_and_asks_for_a_rate_only_for_a_cut_or_bulk()
    {
        var (email, password) = await app.App.CreateUserAsync(onboarded: false);
        await using var phone = await app.PhoneAsync(E2EFixture.Chromium);
        await phone.SignInAsync(email, password);
        await phone.GoAsync("/welcome");
        var rate = phone.Page.Locator("[name=targetRatePercentPerWeek]");

        (await phone.Page.IsCheckedAsync("input[name=goal][value=Maintain]")).Should().BeTrue();
        (await rate.IsVisibleAsync()).Should().BeFalse();
        (await rate.IsDisabledAsync()).Should().BeTrue("a hidden field must not block the form as required");

        await phone.Page.Locator("label.segment:has(input[value=Cut])").TapAsync();
        (await rate.IsVisibleAsync()).Should().BeTrue();
        (await rate.GetAttributeAsync("placeholder")).Should().Be("0.5");
        (await rate.EvaluateAsync<bool>("e => e.required")).Should().BeTrue();

        await phone.Page.Locator("label.segment:has(input[value=Bulk])").TapAsync();
        (await rate.GetAttributeAsync("placeholder")).Should().Be("0.25");

        // One visible "Goal": the section title. The radio group is named by aria-label only.
        (await phone.Page.Locator("form :text-is('Goal'):visible").CountAsync()).Should().Be(1);
        phone.ShouldHaveNoErrors();
    }

    private async Task<Plate.Core.Domain.UserProfile> ProfileAsync(Phone phone)
    {
        await using var db = app.Db.CreateContext(null);
        var userId = await db.Users.Where(u => u.Email == phone.Email).Select(u => u.Id).SingleAsync();
        return await db.Profiles.IgnoreQueryFilters().AsNoTracking().SingleAsync(p => p.UserId == userId);
    }

    private static Task SavedAsync(Phone phone, string form = "#profile-form") =>
        phone.Page.Locator($"{form}.is-saved").WaitForAsync();

    [Fact]
    public async Task Settings_save_on_change_and_say_so_under_the_card()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        await phone.WithTargetsAsync(app);
        await phone.GoAsync("/settings");
        await phone.NavigateByAsync(() => phone.Page.Locator("a[href='/settings/profile']").TapAsync());
        (await phone.Page.Locator("#profile-form button[type=submit]:visible").CountAsync()).Should().Be(0, "there is no Save button");

        await phone.Page.FillAsync("#heightCm", "176");
        await phone.Page.Locator("#heightCm").BlurAsync();
        await SavedAsync(phone);
        (await ProfileAsync(phone)).HeightCm.Should().Be(176);

        // "Saved" shows right under the Profile card, not at the bottom of the page.
        var status = await phone.Page.EvaluateAsync<bool>(
            "() => document.querySelector('#heightCm').closest('.list').nextElementSibling.matches('.autosave-status')");
        status.Should().BeTrue();

        await phone.GoAsync("/settings/goal");
        await phone.Page.Locator(".choice-row:has(input[value=Active])").TapAsync();
        await phone.Page.WaitForFunctionAsync("() => document.querySelector('#goal-form.is-saved') && !document.querySelector('#goal-form.is-dirty')");
        (await ProfileAsync(phone)).ActivityLevel.Should().Be(Plate.Core.Domain.ActivityLevel.Active);
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task A_cut_waits_for_its_rate_and_a_refused_value_shows_why()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        await phone.WithTargetsAsync(app);
        await phone.GoAsync("/settings/goal");

        await phone.Page.Locator("label.segment:has(input[name=goal][value=Cut])").TapAsync();
        var error = phone.Page.Locator("[data-autosave-error]");
        await phone.Page.WaitForFunctionAsync("() => document.activeElement?.id === 'rate'");
        (await error.IsHiddenAsync()).Should().BeTrue("choosing Cut gives the user a chance to enter the rate");
        (await ProfileAsync(phone)).Goal.Should().Be(Plate.Core.Domain.Goal.Maintain, "nothing is saved without a rate");

        await phone.Page.FillAsync("#rate", "0.5");
        await phone.Page.Locator("#rate").BlurAsync();
        await SavedAsync(phone, "#goal-form");
        (await error.IsHiddenAsync()).Should().BeTrue();
        var saved = await ProfileAsync(phone);
        saved.Goal.Should().Be(Plate.Core.Domain.Goal.Cut);
        saved.TargetRatePercentPerWeek.Should().Be(0.5m);

        // The browser's own range check comes first (it stopped this too, with its message); without it, the server's
        // refusal shows under the field, not as a toast, and isn't retried.
        await phone.GoAsync("/settings/profile");
        await phone.Page.EvalOnSelectorAsync("#heightCm", "e => e.removeAttribute('max')");
        await phone.Page.FillAsync("#heightCm", "300");
        await phone.Page.Locator("#heightCm").BlurAsync();
        await phone.Page.Locator("#profile-form.has-error").WaitForAsync();
        (await error.InnerTextAsync()).Should().Contain("Height must be between");
        (await phone.Page.Locator(".toast:not([hidden])").CountAsync()).Should().Be(0);
        (await ProfileAsync(phone)).HeightCm.Should().Be(180);
    }

    [Fact]
    public async Task The_goal_weight_goes_with_a_cut_and_a_wrong_one_does_not_stop_maintain()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium, width: 320);
        await phone.WithTargetsAsync(app, bulgarian: true);
        var goalWeight = phone.Page.Locator("#goalWeightKg");
        Task ChooseAsync(string goal) => phone.Page.Locator($"label.segment:has(input[name=goal][value={goal}])").TapAsync();

        await phone.GoAsync("/settings/goal");
        (await goalWeight.IsHiddenAsync()).Should().BeTrue("there is nothing to reach on Maintain");
        await ChooseAsync("Cut");
        await phone.Page.FillAsync("#rate", "0,5");
        await goalWeight.FillAsync("78,5");
        await goalWeight.BlurAsync();
        await SavedAsync(phone, "#goal-form");
        (await ProfileAsync(phone)).GoalWeightKg.Should().Be(78.5m);
        await phone.GoAsync("/settings");
        (await phone.Page.Locator("a[href='/settings/goal']").TextContentAsync()).Should().Contain("Отслабване · до 78.5 кг · 0.5% на седмица");

        // The wrong value is hidden together with its field, so it can't be what keeps Maintain from being saved.
        await phone.FitsAsync("/settings/goal", "#goal-form input:is(#rate, #goalWeightKg)");
        await goalWeight.FillAsync("7");
        await goalWeight.BlurAsync();
        await phone.Page.Locator("#goal-form.has-error").WaitForAsync();
        await ChooseAsync("Maintain");
        await SavedAsync(phone, "#goal-form");
        (await goalWeight.IsHiddenAsync()).Should().BeTrue();
        var saved = await ProfileAsync(phone);
        (saved.Goal, saved.GoalWeightKg).Should().Be((Plate.Core.Domain.Goal.Maintain, 78.5m), "it is kept for the next cut");

        // On a bulk it would be behind already, so the field is emptied, and filled in again on the way back.
        await phone.GoAsync("/settings/goal");
        await ChooseAsync("Bulk");
        (await goalWeight.InputValueAsync()).Should().BeEmpty();
        await ChooseAsync("Cut");
        (await goalWeight.InputValueAsync()).Should().Be("78.5", "1.5 kg are still ahead");
        await ChooseAsync("Bulk");
        (await goalWeight.InputValueAsync()).Should().BeEmpty();
        await ChooseAsync("Cut");
        (await goalWeight.InputValueAsync()).Should().Be("78.5");
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task A_passkey_is_added_signs_in_and_unlocks_the_admin_area()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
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
        (await Plate.Web.Cli.RoleCommand.RunAsync(app.App.Services, ["role", "grant", "dev", "--email", phone.Email], new StringWriter())).Should().Be(0);

        // Add one in Settings.
        await phone.GoAsync("/settings/security");
        await phone.NavigateByAsync(() => phone.Page.Locator("[data-module=passkey-add]").TapAsync());
        await using (var db = app.Db.CreateContext(null))
        {
            var userId = await app.UserIdAsync(phone);
            (await db.UserPasskeys.CountAsync(p => p.UserId == userId)).Should().Be(1);
        }

        // Sign in with it, with no password, from the button. The virtual authenticator would also answer the autofill
        // request the page starts on its own (a person has to pick the passkey there), racing the button; so autofill
        // is reported unavailable here.
        await phone.Page.AddInitScriptAsync("PublicKeyCredential.isConditionalMediationAvailable = () => Promise.resolve(false);");
        await phone.Page.Context.ClearCookiesAsync();
        await phone.GoAsync("/account/login");
        await phone.Page.Locator("[data-module=passkey-login]").TapAsync();
        await phone.Page.WaitForURLAsync(url => !url.Contains("/account/login"));

        // And unlock the admin area.
        await phone.GoAsync("/admin/unlock");
        await phone.Page.Locator("[data-module=passkey-unlock]").TapAsync();
        await phone.Page.WaitForURLAsync(url => new Uri(url).AbsolutePath.StartsWith("/admin") && !url.Contains("/unlock"));
        (await phone.Page.Locator("main").InnerTextAsync()).Should().Contain("Lock now");
        phone.ShouldHaveNoErrors();
    }
}
