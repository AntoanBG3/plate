using FluentAssertions;
using Microsoft.Playwright;
using Plate.Core.Domain;

namespace Plate.E2E.Tests;

/// <summary>The end of a rest on screen (SPEC 7).</summary>
public class RestOverFlowTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    /// <summary>A workout with one set logged and its rest about to end.</summary>
    private async Task<Phone> RestEndingAsync(string browser, int width, bool bulgarian, Theme theme, int inMs)
    {
        var phone = await app.SignedInPhoneAsync(browser, width: width);
        await phone.SetLayoutAsync(app, bulgarian, theme);
        await phone.StartSessionAsync(await phone.CreateTemplateAsync(app, "Legs", "Squat"));
        await phone.LogSetAsync(phone.Page.Locator(".rows.working .set-row").First, "60", "8");
        await phone.Page.Locator("#rest-timer:not([hidden])").WaitForAsync();
        await phone.Page.Locator(".set-row.done").WaitForAsync();
        await EndRestInAsync(phone, inMs);
        return phone;
    }

    private static Task EndRestInAsync(Phone phone, int ms) => phone.Page.EvaluateAsync(
        "ms => { const k = Object.keys(localStorage).find(k => k.startsWith('gym.restTimer.v2.')); const s = JSON.parse(localStorage[k]); s.end = Date.now() + ms; s.beeped = false; localStorage[k] = JSON.stringify(s); }", ms);

    [Theory]
    [MemberData(nameof(PhoneLayouts.Cases), MemberType = typeof(PhoneLayouts))]
    public async Task The_screen_flashes_and_still_takes_a_tap_on_Undo(string browser, int width, bool bulgarian, Theme theme)
    {
        await using var phone = await RestEndingAsync(browser, width, bulgarian, theme, 60_000);
        var page = phone.Page;
        // An Undo toast is on screen when the rest ends.
        await phone.SwipeLeftAsync(page.Locator(".set-row.done .set-n"), 200);
        await page.Locator(".set-row.done .set-delete").TapAsync();
        var undo = page.Locator(".toast-action button");
        await undo.WaitForAsync();
        await EndRestInAsync(phone, 300);
        var flash = page.Locator("#rest-flash");
        await flash.WaitForAsync();

        (await undo.EvaluateAsync<bool>("b => { const r = b.getBoundingClientRect(); return b.contains(document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2)); }")).Should().BeTrue("the flash lets taps through");
        await undo.TapAsync();
        await page.Locator(".set-row.done").WaitForAsync();
        await flash.WaitForAsync(new() { State = WaitForSelectorState.Hidden });
    }

    [Theory]
    [MemberData(nameof(PhoneLayouts.Cases), MemberType = typeof(PhoneLayouts))]
    public async Task The_pocket_lock_takes_every_tap_until_it_is_held(string browser, int width, bool bulgarian, Theme theme)
    {
        await using var phone = await RestEndingAsync(browser, width, bulgarian, theme, 60_000);
        var page = phone.Page;
        var check = await Phone.BoxAsync(page.Locator(".rows.working .set-row:not(.done) .done-btn").First);
        var (x, y) = (check.X + check.Width / 2, check.Y + check.Height / 2);
        await page.Locator("[data-pocket-lock]").TapAsync();
        var locked = page.Locator("#pocket-lock");
        await locked.WaitForAsync();
        (await locked.Locator("[data-rest-time]").IsVisibleAsync()).Should().BeTrue();

        // Taps, a short hold and a finger that slides leave it locked.
        await page.Touchscreen.TapAsync(x, y);
        await page.Mouse.MoveAsync(x, y);
        await page.Mouse.DownAsync();
        await page.WaitForTimeoutAsync(500);
        await page.Mouse.UpAsync();
        await page.Mouse.DownAsync();
        await page.Mouse.MoveAsync(x - 60, y);
        await page.WaitForTimeoutAsync(1200);
        (await locked.IsVisibleAsync()).Should().BeTrue();
        await page.Mouse.UpAsync();

        await EndRestInAsync(phone, 200);
        await page.Locator("#rest-flash").WaitForAsync();
        (await page.EvaluateAsync<bool>("Number(getComputedStyle(document.getElementById('rest-flash')).zIndex) > Number(getComputedStyle(document.getElementById('pocket-lock')).zIndex)")).Should().BeTrue();

        // Held over the ✓ for a second, it goes without logging the set under it.
        await page.Mouse.MoveAsync(x, y);
        await page.Mouse.DownAsync();
        await locked.WaitForAsync(new() { State = WaitForSelectorState.Hidden });
        await page.Mouse.UpAsync();
        await page.WaitForTimeoutAsync(300);
        (await page.Locator(".rows.working .set-row:is(.done, .pending)").CountAsync()).Should().Be(1);

        await page.Locator("[data-pocket-lock]").TapAsync();
        await locked.WaitForAsync();
        await page.Keyboard.PressAsync("Enter");
        await locked.WaitForAsync(new() { State = WaitForSelectorState.Hidden });
    }

    [Fact]
    public async Task With_reduced_motion_it_is_one_steady_tint()
    {
        await using var phone = await RestEndingAsync(E2EFixture.Chromium, 390, false, Theme.Dark, 60_000);
        await phone.Page.EmulateMediaAsync(new() { ReducedMotion = ReducedMotion.Reduce });
        await EndRestInAsync(phone, 300);
        await phone.Page.Locator("#rest-flash").WaitForAsync();
        (await phone.Page.Locator("#rest-flash").EvaluateAsync<string>("e => getComputedStyle(e).animationName + ' ' + getComputedStyle(e).opacity")).Should().Be("none 0.35");
    }
}
