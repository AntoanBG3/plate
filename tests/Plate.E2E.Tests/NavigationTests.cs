using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace Plate.E2E.Tests;

/// <summary>Soft navigation: taps during a page transition, and keeping the user's place after a change (Phase 11).</summary>
public class NavigationTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    [Fact]
    public async Task Resending_a_food_form_after_a_lost_response_retries_and_saves_once()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        await phone.GoAsync("/food");
        await phone.Page.EvaluateAsync("""
            () => {
                const original = window.fetch;
                window.__quickAttempts = 0;
                window.fetch = async (url, options) => {
                    const response = await original(url, options);
                    if (new URL(url, location.href).pathname === "/food/quick" && options?.method === "POST" && ++window.__quickAttempts === 1) {
                        throw new TypeError("Synthetic lost acknowledgement after save");
                    }
                    return response;
                };
            }
            """);
        await phone.Page.Locator("#meal-dinner .fd-add").TapAsync();
        await phone.Page.Locator("#add-sheet-dinner [data-sheet-open='quick-sheet']").TapAsync();
        await phone.Page.Locator("#quick-body input[name=description]").FillAsync("Retry intent");
        await phone.Page.Locator("#quick-body input[name=kcal]").FillAsync("650");
        var submit = phone.Page.Locator("#quick-body button[type=submit]");
        await phone.NavigateByAsync(() => submit.TapAsync(), "/food");
        (await phone.Page.EvaluateAsync<int>("() => window.__quickAttempts")).Should().Be(2);
        (await phone.Page.Locator("#toast").IsHiddenAsync()).Should().BeTrue("the reconnecting toast hides once the retry succeeds");
        await using var db = app.Db.CreateContext(null);
        var userId = await db.Users.Where(x => x.Email == phone.Email).Select(x => x.Id).SingleAsync();
        (await db.FoodLog.IgnoreQueryFilters().CountAsync(x => x.UserId == userId)).Should().Be(1);
        (await db.FoodLogRequests.IgnoreQueryFilters().CountAsync(x => x.UserId == userId)).Should().Be(1);
    }

    private static async Task<bool> InViewAsync(Phone phone, string selector) =>
        await phone.Page.Locator(selector).First.EvaluateAsync<bool>(
            "e => { const r = e.getBoundingClientRect(); return r.top >= 0 && r.top < innerHeight - 80; }");

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task A_tap_during_a_page_transition_reaches_the_new_page(string browser)
    {
        await using var phone = await app.SignedInPhoneAsync(browser);
        await phone.CreateTemplateAsync(app, "Upper", "Bench press");
        await phone.GoAsync("/today");

        await phone.TapAsync(".tabbar a[href='/train']");
        await phone.Page.WaitForURLAsync("**/train");
        // Straight away, while the slide is still running.
        await phone.Page.WaitForTimeoutAsync(60);
        await phone.NavigateByAsync(() => phone.Page.Locator("a[href='/train/history']").TapAsync(new() { Force = true }));
        phone.Page.Url.Should().EndWith("/train/history");
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task A_form_sent_back_with_an_error_scrolls_to_the_message()
    {
        // The page keeps its place after a post, which left the error banner above the screen while the user looked
        // at the Save button they had just pressed.
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        // A phone with the keyboard up: Save sits well below the top of the form.
        await phone.Page.SetViewportSizeAsync(390, 500);
        var today = Plate.Core.Time.UserClock.Today(DateTimeOffset.UtcNow, Plate.Core.Domain.UserProfile.DefaultTimeZoneId).ToString("yyyy-MM-dd");
        // Refused by the server: the barcode is already shared and this form shares it too.
        var code = BarcodeFieldTests.NewEan();
        await using (var other = await app.SignedInPhoneAsync(E2EFixture.Chromium))
        {
            await other.GoAsync($"/food/add?date={today}&meal=Lunch&tab=manual");
            await FillManualAsync(other, "Shared kefir e2e", code);
            await other.NavigateByAsync(() => other.Page.Locator("form[action='/food/items'] button[type=submit]").TapAsync(), "/food");
        }
        await phone.GoAsync($"/food/add?date={today}&meal=Lunch&tab=manual");
        await FillManualAsync(phone, "My kefir e2e", code);
        var save = phone.Page.Locator("form[action='/food/items'] button[type=submit]");
        await phone.Page.EvaluateAsync("() => window.scrollTo(0, document.body.scrollHeight)");
        (await phone.Page.EvaluateAsync<double>("() => scrollY")).Should().BeGreaterThan(300);

        await phone.NavigateByAsync(() => save.TapAsync());

        var banner = phone.Page.Locator("#main .banner.is-error");
        await banner.WaitForAsync();
        (await banner.EvaluateAsync<bool>("el => { const r = el.getBoundingClientRect(); return r.top >= 0 && r.bottom <= innerHeight; }"))
            .Should().BeTrue("the error is on screen");
        phone.ShouldHaveNoErrors();
    }

    private static async Task FillManualAsync(Phone phone, string name, string code)
    {
        await phone.Page.FillAsync("#m-name", name);
        await phone.Page.FillAsync("#m-barcode", code);
        await phone.Page.FillAsync("#m-kcal", "60");
        await phone.Page.FillAsync("#m-protein", "3");
        await phone.Page.FillAsync("#m-carbs", "4");
        await phone.Page.FillAsync("#m-fat", "3");
        await phone.Page.FillAsync("#m-grams", "150");
        await phone.Page.Locator("form input.switch[name=share]").SetCheckedAsync(true);
    }

    [Fact]
    public async Task Removing_the_last_exercise_of_a_long_template_keeps_the_place()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        var template = await phone.CreateTemplateAsync(app, "Long", "Bench press", "Barbell row", "Overhead press", "Dumbbell row", "Lat pulldown", "Dip");
        await phone.GoAsync($"/train/templates/{template}");
        await phone.Page.EvaluateAsync("() => window.scrollTo(0, document.body.scrollHeight)");
        var before = await phone.Page.EvaluateAsync<double>("() => scrollY");
        before.Should().BeGreaterThan(500);

        var last = phone.Page.Locator(".exercise").Last;
        await last.Locator("[data-menu-trigger]").TapAsync();
        await phone.NavigateByAsync(() => last.Locator("form[action$='/remove'] button").TapAsync());

        (await phone.Page.EvaluateAsync<double>("() => scrollY")).Should().BeGreaterThan(before - 400, "the page stays where it was");
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task Quick_add_shows_the_meal_it_went_into()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        await phone.GoAsync("/food");
        var dinner = phone.Page.Locator("#meal-dinner");
        await dinner.ScrollIntoViewIfNeededAsync();
        await dinner.Locator(".fd-add").TapAsync();
        await phone.Page.Locator("#add-sheet-dinner [data-sheet-open='quick-sheet']").TapAsync();
        await phone.Page.Locator("#quick-body input[name=kcal]").FillAsync("650");
        await phone.NavigateByAsync(() => phone.Page.Locator("#quick-body button[type=submit]").TapAsync());

        (await InViewAsync(phone, "#meal-dinner")).Should().BeTrue();
        (await dinner.Locator(".row-link").First.TextContentAsync()).Should().Contain("650");
        phone.ShouldHaveNoErrors();
    }

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    public async Task Offline_a_page_that_cannot_load_shows_the_offline_page(string browser)
    {
        await using var phone = await app.SignedInPhoneAsync(browser);
        await phone.GoAsync("/today");
        await phone.Page.EvaluateAsync("() => navigator.serviceWorker.ready.then(() => true)");

        await phone.Page.Context.SetOfflineAsync(true);
        try
        {
            await phone.Page.GotoAsync("/progress");
            (await phone.Page.TitleAsync()).Should().Be("Offline · Plate");
        }
        finally
        {
            await phone.Page.Context.SetOfflineAsync(false);
        }

        // Back online: offline.js polls /health and reloads the page automatically.
        await phone.Page.WaitForFunctionAsync("() => document.title !== 'Offline · Plate'");
        new Uri(phone.Page.Url).AbsolutePath.Should().Be("/progress");
    }

    // Chromium only: the virtual authenticator is a Chrome DevTools feature. It stands in for Face ID: resident key,
    // user verification done (the app requires it, SPEC 12).
}
