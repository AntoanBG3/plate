using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;

namespace Plate.E2E.Tests;

/// <summary>
/// The Undo toast (SPEC 7): where it sits, how long it stays, and that Undo always goes through. The toast's timer runs on
/// Playwright's clock, moved on with RunForAsync rather than waited out; the server accepts undo for minutes, not seconds.
/// </summary>
public class UndoToastTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    private async Task<int> QuickEntryAsync(Phone phone, string date, string name)
    {
        await phone.PostAsync("/food/quick", new() { ["date"] = date, ["meal"] = "Lunch", ["description"] = name, ["kcal"] = "500" });
        await using var db = app.Db.CreateContext(null);
        return await db.FoodLog.IgnoreQueryFilters().Where(e => e.Description == name).Select(e => e.Id).SingleAsync();
    }

    private async Task<bool> IsDeletedAsync(int id)
    {
        await using var db = app.Db.CreateContext(null);
        return await db.FoodLog.IgnoreQueryFilters().Where(e => e.Id == id).Select(e => e.DeletedAt != null).SingleAsync();
    }

    private static async Task PauseClockAsync(Phone phone)
    {
        await phone.Page.EmulateMediaAsync(new() { ReducedMotion = ReducedMotion.Reduce });
        var pauseAt = DateTime.UtcNow;
        await phone.Page.Clock.InstallAsync(new() { TimeDate = pauseAt.AddMinutes(-1) });
        await phone.Page.Clock.PauseAtAsync(pauseAt);
    }

    [Fact]
    public async Task Undo_restores_a_deleted_entry_whenever_it_is_tapped_while_shown()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        var date = Workouts.Today;
        await phone.GoAsync("/food");
        await PauseClockAsync(phone);

        foreach (var delayMs in new[] { 500, 5500 })
        {
            var id = await QuickEntryAsync(phone, date, $"Undo test {delayMs} {Guid.NewGuid():N}");
            await phone.GoAsync($"/food/entries/{id}");
            await phone.NavigateByAsync(() => phone.Page.Locator("form[action$='/delete'] button").TapAsync());
            (await IsDeletedAsync(id)).Should().BeTrue();
            var button = phone.Page.Locator("#toast:not([hidden]) .toast-action button");
            await button.WaitForAsync();

            // Time spent on browser and database calls doesn't count towards the six seconds.
            await phone.Page.Clock.RunForAsync(delayMs);
            (await button.IsVisibleAsync()).Should().BeTrue($"the toast should still show {delayMs} ms in");
            var undo = await Phone.BoxAsync(button);
            await phone.NavigateByAsync(() => phone.Page.Touchscreen.TapAsync(undo.X + undo.Width / 2, undo.Y + undo.Height / 2));
            (await IsDeletedAsync(id)).Should().BeFalse($"Undo tapped {delayMs} ms after the delete should restore it");
        }

        phone.ShouldHaveNoErrors();
    }

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task Workouts_hidden_on_Today_come_back_with_Undo(string browser)
    {
        await using var phone = await app.SignedInPhoneAsync(browser);
        await phone.GoAsync("/today");
        var section = phone.Page.Locator("[data-workout]");
        var buttons = await phone.Page.Locator(".empty-actions .btn").AllAsync();
        var boxes = await Task.WhenAll(buttons.Select(Phone.BoxAsync));
        boxes.Should().HaveCount(3);
        boxes.Select(b => (b.X, b.Width, b.Height)).Distinct().Should().ContainSingle("the three buttons are alike");
        (boxes[2].Y - boxes[1].Y).Should().BeApproximately(boxes[1].Y - boxes[0].Y, 0.5f, "and evenly spaced");

        await phone.NavigateByAsync(() => buttons[2].TapAsync(), "/today");
        (await section.CountAsync()).Should().Be(0);

        await phone.NavigateByAsync(() => phone.TapAsync("#toast:not([hidden]) .toast-action button"), "/today");
        (await section.CountAsync()).Should().Be(1);
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task A_toast_shown_while_the_last_one_fades_stays()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        await phone.Page.Clock.InstallAsync();
        await phone.GoAsync("/today");
        await phone.Page.EvaluateAsync("""
            () => {
                const toast = document.getElementById("toast");
                const animate = toast.animate.bind(toast);
                window.__faded = false;
                toast.animate = (...args) => {
                    const anim = animate(...args);
                    window.__faded = true;
                    // Hold the fade mid-flight so the test isn't racing 160 ms of wall time on a busy runner.
                    anim.pause();
                    return anim;
                };
                window.gymToast("first");
            }
            """);
        await phone.Page.Clock.RunForAsync(5_050); // its five seconds are over; hideToast starts the fade

        var shown = await phone.Page.EvaluateAsync<bool>("""
            async () => {
                const toast = document.getElementById("toast");
                const fading = window.__faded && toast.getAnimations().length > 0 && !toast.hidden;
                window.gymToast("second");
                await Promise.resolve(); await Promise.resolve(); await Promise.resolve();
                return fading && !toast.hidden && toast.textContent === "second";
            }
            """);

        shown.Should().BeTrue();
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task Undo_works_at_once_on_a_toast_that_took_the_place_of_another()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        await phone.GoAsync("/today");

        // The one before went away in the same moment, as when one answer in the admin area follows another.
        var swallowed = await phone.Page.EvaluateAsync<bool>("""
            () => {
                window.gymToast("first", { label: "Undo", url: "/nowhere" });
                window.gymToast.hide();
                window.gymToast("second", { label: "Undo", url: "/nowhere" });
                const button = document.querySelector("#toast button");
                const r = button.getBoundingClientRect();
                let reached = false;
                button.addEventListener("click", (event) => { reached = true; event.stopImmediatePropagation(); }, { capture: true });
                button.dispatchEvent(new MouseEvent("click", { bubbles: true, cancelable: true, clientX: r.left + 5, clientY: r.top + 5 }));
                return !reached;
            }
            """);

        swallowed.Should().BeFalse();
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task The_toast_stays_while_pressed()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        await phone.Page.Clock.InstallAsync();
        var date = Workouts.Today;
        await phone.GoAsync("/food");
        var id = await QuickEntryAsync(phone, date, $"Hold test {Guid.NewGuid():N}");
        await phone.GoAsync($"/food/entries/{id}");
        await phone.NavigateByAsync(() => phone.Page.Locator("form[action$='/delete'] button").TapAsync());

        var message = await Phone.BoxAsync(phone.Page.Locator("#toast > span"));
        await phone.Page.Mouse.MoveAsync(message.X + 10, message.Y + message.Height / 2);
        await phone.Page.Mouse.DownAsync();
        await phone.Page.Clock.RunForAsync(7000);
        // The fade out runs in real time, so a toast that did time out is only hidden once it finishes.
        await phone.AnimationsDoneAsync("#toast");
        (await phone.Page.Locator("#toast").IsHiddenAsync()).Should().BeFalse("a pressed toast doesn't time out");
        await phone.Page.Mouse.UpAsync();

        await phone.Page.Clock.RunForAsync(6000);
        await phone.Page.Locator("#toast").WaitForAsync(new() { State = Microsoft.Playwright.WaitForSelectorState.Hidden, Timeout = 2000 });
        phone.ShouldHaveNoErrors();
    }

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task During_a_rest_the_toast_sits_above_the_timer_and_a_late_tap_never_skips_the_rest(string browser)
    {
        await using var phone = await app.SignedInPhoneAsync(browser);
        await phone.Page.Clock.InstallAsync();
        var template = await phone.CreateTemplateAsync(app, "Upper", "Bench press");
        await phone.StartSessionAsync(template);
        var row = phone.Page.Locator(".rows.working .set-row").First;
        await phone.LogSetAsync(row, "60", "10");
        await phone.Page.Locator(".rows.working .set-row.done").First.WaitForAsync();
        await phone.Page.Locator("#rest-timer:not([hidden])").WaitForAsync();

        // Delete the set: swipe it open and tap Delete.
        await phone.SwipeLeftAsync(row.Locator(".set-n"), 200);
        await row.Locator(".set-delete").TapAsync();
        await phone.Page.Locator("#toast:not([hidden]) .toast-action").WaitForAsync();
        await phone.AnimationsDoneAsync("#toast");
        await phone.AnimationsDoneAsync("#rest-timer");

        var toast = await Phone.BoxAsync(phone.Page.Locator("#toast"));
        var timer = await Phone.BoxAsync(phone.Page.Locator("#rest-timer"));
        Phone.Overlap(toast, timer).Should().BeFalse("the toast must not cover the rest timer");

        // Where Undo was, tapped just after the toast went away.
        var undo = await Phone.BoxAsync(phone.Page.Locator("#toast .toast-action button"));
        await phone.Page.Clock.RunForAsync(6000);
        await phone.Page.Locator("#toast").WaitForAsync(new() { State = Microsoft.Playwright.WaitForSelectorState.Hidden, Timeout = 2000 });
        await phone.Page.Mouse.ClickAsync(undo.X + undo.Width / 2, undo.Y + undo.Height / 2);
        (await phone.Page.Locator("#rest-timer").IsVisibleAsync()).Should().BeTrue("a late Undo tap must not land on Skip");
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task A_food_entry_can_be_swiped_away_and_the_totals_follow()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        var date = Workouts.Today;
        await phone.GoAsync("/food");
        var id = await QuickEntryAsync(phone, date, $"Swipe test {Guid.NewGuid():N}");
        await phone.GoAsync("/food");
        (await phone.Page.Locator(".fd-kcal").TextContentAsync()).Should().Be("500");

        var row = phone.Page.Locator("[data-swipe-row]").First;
        await phone.SwipeLeftAsync(row.Locator(".swipe-content"));
        phone.Page.Url.Should().EndWith("/food", "a swipe is not a tap on the row");
        await phone.NavigateByAsync(() => row.Locator(".set-delete").TapAsync());

        (await IsDeletedAsync(id)).Should().BeTrue();
        (await phone.Page.Locator(".fd-kcal").TextContentAsync()).Should().Be("0");
        await phone.Page.Locator("#toast:not([hidden]) .toast-action").WaitForAsync();
        phone.ShouldHaveNoErrors();
    }
}
