using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Plate.Core.Reminders;

namespace Plate.E2E.Tests;

/// <summary>Settings → Notifications (SPEC 6.9), on a phone in Bulgarian.</summary>
public class NotificationsFlowTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    // A test browser has no push service to subscribe with, so the subscription is made up; the rest is the page's own.
    private const string FakePush = """
        (() => {
            let current = null;
            const encode = (bytes) => btoa(String.fromCharCode(...bytes)).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");
            // Without a window, Chromium starts with notifications blocked.
            const permission = (value) => { Object.defineProperty(Notification, "permission", { value, configurable: true }); return value; };
            permission("default");
            Notification.requestPermission = async () => permission("granted");
            PushManager.prototype.getSubscription = async () => current;
            PushManager.prototype.subscribe = async (options) => {
                const pair = await crypto.subtle.generateKey({ name: "ECDH", namedCurve: "P-256" }, true, ["deriveBits"]);
                const p256dh = encode(new Uint8Array(await crypto.subtle.exportKey("raw", pair.publicKey)));
                current = {
                    endpoint: "https://fcm.googleapis.com/fcm/send/" + crypto.randomUUID(),
                    options,
                    toJSON: () => ({ keys: { p256dh, auth: encode(crypto.getRandomValues(new Uint8Array(16))) } }),
                    unsubscribe: async () => { current = null; return true; },
                };
                return current;
            };
        })();
        """;

    [Fact]
    public async Task Notifications_are_turned_on_for_this_phone_and_the_reminder_saves_itself()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium, 320);
        await phone.WithTargetsAsync(app, bulgarian: true);
        await phone.Page.AddInitScriptAsync(FakePush);
        var userId = await app.UserIdAsync(phone);
        await using var db = app.Db.CreateContext(userId);

        await phone.GoAsync("/settings");
        await phone.NavigateByAsync(() => phone.TapAsync("main a[href='/settings/notifications']"), "/settings/notifications");
        var toggle = phone.Page.Locator("[data-push-switch]");
        (await toggle.IsCheckedAsync()).Should().BeFalse();
        (await phone.Page.Locator("[data-push-off]").IsVisibleAsync()).Should().BeTrue("nothing turned on below reaches this phone yet");
        await toggle.TapAsync();
        await phone.Page.Locator("[data-push-test]").WaitForAsync();
        (await phone.Page.Locator("[data-push-off]").IsVisibleAsync()).Should().BeFalse();
        (await db.PushSubscriptions.CountAsync()).Should().Be(1);
        await phone.TapAsync(".info-btn[aria-label=\"За известията на това устройство\"]");
        await phone.Page.Locator(".info-popover.is-open", new() { HasTextString = "се включва" }).WaitForAsync();
        await phone.TapAsync(".large-title");

        (await phone.Page.Locator("#reminder-time, .day-choices").Filter(new() { Visible = true }).CountAsync()).Should().Be(0, "the reminder is off");
        await phone.TapAsync("[name=weighInReminder][type=checkbox]");
        await phone.TapAsync(".day-choices label:last-child");
        await phone.Page.FillAsync("#reminder-time", "06:45");
        await phone.Page.Locator("form.is-saved").WaitForAsync(new() { State = Microsoft.Playwright.WaitForSelectorState.Attached });
        await phone.FitsAsync("/settings/notifications", "main .switch-row, main .day-choices span, main .btn, main input[type=time]");
        var profile = await db.Profiles.AsNoTracking().SingleAsync();
        (profile.WeighInReminder, profile.WeighInReminderTime, profile.WeighInReminderDays).Should().Be((true, new TimeOnly(6, 45), WeekDays.All & ~WeekDays.Sunday));
        (await phone.Page.Locator(".day-choices span").AllTextContentsAsync()).Should().StartWith("Пн");

        // The made-up subscription went with the reload, as when a browser drops one: it shows as off.
        (await toggle.IsCheckedAsync()).Should().BeFalse();
        await toggle.TapAsync();
        await phone.Page.Locator("[data-push-test]").WaitForAsync();
        var before = await db.PushSubscriptions.CountAsync();
        await toggle.TapAsync();
        await phone.Page.Locator("[data-push-test]").WaitForAsync(new() { State = Microsoft.Playwright.WaitForSelectorState.Hidden });
        (await db.PushSubscriptions.CountAsync()).Should().Be(before - 1);
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task Today_suggests_notifications_after_the_Home_Screen_card_and_turns_them_on()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium, 320);
        await phone.WithTargetsAsync(app, bulgarian: true);
        await phone.Page.AddInitScriptAsync(FakePush);
        await phone.Page.AddInitScriptAsync("Object.defineProperty(Navigator.prototype, 'userAgent', { get: () => 'Mozilla/5.0 (Linux; Android 15; Pixel 9) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/141.0.0.0 Mobile Safari/537.36', configurable: true });");
        var card = phone.Page.Locator("[data-module=push-card]");

        await phone.GoAsync("/today");
        await phone.TapAsync("[data-install-dismiss]");
        (await card.IsVisibleAsync()).Should().BeFalse("one suggestion at a time");
        await phone.GoAsync("/today");
        await card.WaitForAsync();
        await phone.FitsAsync("/today", "[data-module=push-card] .btn, .empty-actions .btn");

        await phone.NavigateByAsync(() => card.Locator("[data-push-on]").TapAsync(), "/settings/notifications");
        (await phone.Page.Locator("[data-push-switch]").IsCheckedAsync()).Should().BeTrue();
        await using var db = app.Db.CreateContext(await app.UserIdAsync(phone));
        (await db.PushSubscriptions.CountAsync()).Should().Be(1);

        // Turning them off again is a choice, so Today leaves it at that.
        await phone.Page.Locator("[data-push-switch]").TapAsync();
        await phone.Page.Locator("[data-push-test]").WaitForAsync(new() { State = Microsoft.Playwright.WaitForSelectorState.Hidden });
        await phone.GoAsync("/today");
        (await card.IsVisibleAsync()).Should().BeFalse();
        phone.ShouldHaveNoErrors();
    }

    [Theory]
    [InlineData(E2EFixture.WebKit, 390)]
    public async Task A_browser_without_push_says_what_to_do(string browser, int width)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, width);
        await phone.Page.AddInitScriptAsync("delete window.PushManager;");
        await phone.GoAsync("/settings/notifications");

        (await phone.Page.Locator("[data-push-state=ready]").Filter(new() { Visible = true }).CountAsync()).Should().Be(0);
        (await phone.Page.Locator("[data-push-state=install], [data-push-state=unsupported]").Filter(new() { Visible = true }).CountAsync()).Should().Be(1);
        phone.ShouldHaveNoErrors();
    }
}
