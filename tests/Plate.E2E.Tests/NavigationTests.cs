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

    // Chromium only: Playwright's WebKit fails an offline load before the service worker can answer it. Safari on the
    // iPhone does answer it; that is on the iOS checklist.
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

    /// <summary>
    /// A picker that shows the same page with another choice stays under the finger. The links among them scrolled to
    /// the top, and the language, which loads the page again in full, did too.
    /// </summary>
    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task Another_choice_on_the_same_page_keeps_the_place(string browser)
    {
        await using var phone = await app.SignedInPhoneAsync(browser);
        await phone.WithTargetsAsync(app);
        var userId = await app.UserIdAsync(phone);
        await using (var db = app.Db.CreateContext(userId))
        {
            var today = Plate.Core.Time.UserClock.Today(DateTimeOffset.UtcNow, Plate.Core.Domain.UserProfile.DefaultTimeZoneId);
            db.Bodyweights.AddRange(Enumerable.Range(1, 12).Select(week => new Plate.Core.Domain.BodyweightEntry { UserId = userId, Date = today.AddDays(-7 * week), WeightKg = 80 + week }));
            await db.SaveChangesAsync();
        }

        // Low enough that every one of these pages is longer than the screen.
        await phone.Page.SetViewportSizeAsync(390, 420);
        var moved = new List<string>();
        foreach (var (path, choice) in new[]
        {
            ("/progress", "nav.segmented a:last-child"),
            ("/progress/report", "#report-ranges a:last-child"),
            ("/food/add?meal=Lunch&tab=text", ".mode-tabs a[href*='tab=manual']"),
            // Last, since it changes the language of the rest.
            ("/settings/general", "label:has(input[value=Bulgarian])"),
        })
        {
            await phone.GoAsync(path);
            var control = phone.Page.Locator(choice).First;
            await control.EvaluateAsync("e => window.scrollBy(0, e.getBoundingClientRect().top - 90)");
            (await phone.Page.EvaluateAsync<double>("() => scrollY")).Should().BeGreaterThan(10, $"{path} is scrolled");
            // A section rises into place the first time it is seen, which would count as having moved.
            await phone.Page.WaitForFunctionAsync("s => !document.querySelector(s).closest('.is-pending-rise, .is-rising')", choice);
            const string top = "e => e.getBoundingClientRect().top";
            var before = await control.EvaluateAsync<double>(top);
            await phone.NavigateByAsync(() => control.TapAsync());
            var after = await phone.Page.Locator(choice).First.EvaluateAsync<double>(top);
            if (Math.Abs(after - before) > 2)
            {
                moved.Add($"{path}: from {before:0} to {after:0} px");
            }
        }

        moved.Should().BeEmpty();
        (await phone.Page.EvaluateAsync<string>("() => document.documentElement.lang")).Should().Be("bg", "the last choice was made");
        phone.ShouldHaveNoErrors();
    }
}
