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

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task Moving_a_food_from_its_entry_page_keeps_scroll_position_instead_of_jumping_to_the_new_meal(string browser)
    {
        await using var phone = await app.SignedInPhoneAsync(browser);
        await phone.WithTargetsAsync(app);
        var userId = await app.UserIdAsync(phone);
        var today = Plate.Core.Time.UserClock.Today(DateTimeOffset.UtcNow, Plate.Core.Domain.UserProfile.DefaultTimeZoneId);
        await using (var db = app.Db.CreateContext(userId))
        {
            for (var i = 1; i <= 6; i++)
            {
                db.FoodLog.Add(new Plate.Core.Domain.FoodLogEntry
                {
                    UserId = userId, Date = today, Meal = Plate.Core.Domain.Meal.Breakfast,
                    Description = $"Breakfast item {i}", Grams = 0, Kcal = 100, ProteinG = 10, CarbsG = 10, FatG = 2,
                    Source = Plate.Core.Domain.EntrySource.Quick, CreatedAt = DateTimeOffset.UtcNow.AddMinutes(i),
                });
            }
            await db.SaveChangesAsync();
        }

        await phone.Page.SetViewportSizeAsync(390, 560);
        await phone.GoAsync("/today");
        await phone.NavigateByAsync(() => phone.Page.Locator(".tabbar a[href='/food']").TapAsync(), "/food");
        var entry = phone.Page.Locator("#meal-breakfast a.fd-entry", new() { HasText = "Breakfast item 5" });
        await entry.EvaluateAsync("e => window.scrollBy(0, e.getBoundingClientRect().top - 160)");
        await phone.Page.WaitForFunctionAsync("s => !document.querySelector(s).closest('.is-pending-rise, .is-rising')", "#meal-breakfast .fd-entry");
        var scrolled = await phone.Page.EvaluateAsync<double>("() => scrollY");
        scrolled.Should().BeGreaterThan(200);

        await phone.NavigateByAsync(() => entry.EvaluateAsync("el => el.click()"));
        await phone.Page.Locator("select[name=meal]").SelectOptionAsync("Dinner");
        await phone.NavigateByAsync(() => phone.Page.Locator("form[action$='/quick'] button[type=submit]").TapAsync(), "/food");

        (await phone.Page.EvaluateAsync<double>("() => scrollY")).Should().BeApproximately(scrolled, 4, "moving an item from Breakfast to Dinner keeps the user at Breakfast instead of jumping to Dinner");
        (await phone.Page.Locator("#meal-dinner").InnerTextAsync()).Should().Contain("Breakfast item 5");
        (await phone.Page.Locator("#meal-breakfast").InnerTextAsync()).Should().NotContain("Breakfast item 5");
        await phone.Page.Locator("#toast:not([hidden]) .toast-action").WaitForAsync();

        // Saving popped the entry off history instead of duplicating /food, so Back returns straight to Today.
        await phone.NavigateByAsync(() => phone.Page.EvaluateAsync("() => history.back()"), "/today");
        phone.ShouldHaveNoErrors();
    }

    [Theory]
    [InlineData(E2EFixture.Chromium, 390, false)]
    [InlineData(E2EFixture.WebKit, 320, true)]
    public async Task Swiping_a_food_row_reveals_blue_move_beside_delete_moves_it_in_place_and_can_be_undone(string browser, int width, bool bulgarian)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, width);
        await phone.WithTargetsAsync(app, bulgarian: bulgarian);
        var userId = await app.UserIdAsync(phone);
        var today = Plate.Core.Time.UserClock.Today(DateTimeOffset.UtcNow, Plate.Core.Domain.UserProfile.DefaultTimeZoneId);
        await using (var db = app.Db.CreateContext(userId))
        {
            for (var i = 1; i <= 5; i++)
            {
                db.FoodLog.Add(new Plate.Core.Domain.FoodLogEntry
                {
                    UserId = userId, Date = today, Meal = Plate.Core.Domain.Meal.Breakfast,
                    Description = $"Swipe meal {i}", Grams = 0, Kcal = 200, ProteinG = 12, CarbsG = 20, FatG = 5,
                    Source = Plate.Core.Domain.EntrySource.Quick, CreatedAt = DateTimeOffset.UtcNow.AddMinutes(i),
                });
            }
            await db.SaveChangesAsync();
        }

        await phone.Page.SetViewportSizeAsync(width, 560);
        await phone.GoAsync("/food");
        var row = phone.Page.Locator("#meal-breakfast [data-swipe-row]", new() { HasText = "Swipe meal 4" });
        await row.EvaluateAsync("e => window.scrollBy(0, e.getBoundingClientRect().top - 160)");
        await phone.Page.WaitForFunctionAsync("s => !document.querySelector(s).closest('.is-pending-rise, .is-rising')", "#meal-breakfast .fd-entry");
        var scrolled = await phone.Page.EvaluateAsync<double>("() => scrollY");
        scrolled.Should().BeGreaterThan(150);

        await phone.SwipeLeftAsync(row.Locator(".swipe-content"));
        var moveBtn = row.Locator(".swipe-move");
        var deleteBtn = row.Locator(".set-delete");
        (await moveBtn.IsVisibleAsync()).Should().BeTrue();
        (await deleteBtn.IsVisibleAsync()).Should().BeTrue();
        var moveBox = await Phone.BoxAsync(moveBtn);
        var deleteBox = await Phone.BoxAsync(deleteBtn);
        moveBox.X.Should().BeLessThan(deleteBox.X, "Move sits beside Delete");
        moveBox.Width.Should().BeGreaterThanOrEqualTo(44);
        moveBox.Height.Should().BeGreaterThanOrEqualTo(44);
        deleteBox.Width.Should().BeGreaterThanOrEqualTo(44);
        deleteBox.Height.Should().BeGreaterThanOrEqualTo(44);
        (await moveBtn.GetAttributeAsync("aria-label")).Should().Be(bulgarian ? "Премести" : "Move");
        (await deleteBtn.GetAttributeAsync("aria-label")).Should().Be(bulgarian ? "Изтрий" : "Delete");
        (await moveBtn.Locator("svg.icon").IsVisibleAsync()).Should().BeTrue();
        (await deleteBtn.Locator("svg.icon").IsVisibleAsync()).Should().BeTrue();

        await moveBtn.EvaluateAsync("el => el.click()");
        var sheet = phone.Page.Locator("#move-sheet");
        await sheet.WaitForAsync();
        (await sheet.Locator("[data-day-choice][aria-pressed=true]").InnerTextAsync()).Should().Be(bulgarian ? "Днес" : "Today", "a swiped row can go to another day too");
        (await sheet.Locator("[data-move-names]").InnerTextAsync()).Should().Be("Swipe meal 4");
        (await sheet.Locator("button[value='Breakfast']").IsHiddenAsync()).Should().BeTrue("current meal is omitted");
        (await sheet.Locator("button[value='Dinner']").IsVisibleAsync()).Should().BeTrue();

        await phone.NavigateByAsync(() => sheet.Locator("button[value='Dinner']").TapAsync(), "/food");
        (await phone.Page.EvaluateAsync<double>("() => scrollY")).Should().BeApproximately(scrolled, 4, "swipe-move keeps exact scroll position");
        (await phone.Page.Locator("#meal-breakfast").InnerTextAsync()).Should().NotContain("Swipe meal 4");
        (await phone.Page.Locator("#meal-dinner").InnerTextAsync()).Should().Contain("Swipe meal 4");

        // Undo moves it straight back to Breakfast and keeps scroll position.
        var undo = phone.Page.Locator("#toast:not([hidden]) .toast-action button");
        await undo.WaitForAsync();
        await phone.NavigateByAsync(() => undo.TapAsync(), "/food");
        (await phone.Page.EvaluateAsync<double>("() => scrollY")).Should().BeApproximately(scrolled, 4, "undo keeps exact scroll position");
        (await phone.Page.Locator("#meal-breakfast").InnerTextAsync()).Should().Contain("Swipe meal 4");
        (await phone.Page.Locator("#meal-dinner").InnerTextAsync()).Should().NotContain("Swipe meal 4");
        phone.ShouldHaveNoErrors();
    }

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task Back_links_and_subpage_saves_restore_scroll_position_across_the_app(string browser)
    {
        await using var phone = await app.SignedInPhoneAsync(browser);
        var userId = await app.UserIdAsync(phone);
        var today = Plate.Core.Time.UserClock.Today(DateTimeOffset.UtcNow, Plate.Core.Domain.UserProfile.DefaultTimeZoneId);
        await using (var db = app.Db.CreateContext(userId))
        {
            for (var i = 1; i <= 16; i++)
            {
                db.FoodItems.Add(new Plate.Core.Domain.FoodItem
                {
                    OwnerUserId = userId, Name = $"Own food {i:D2}", Source = Plate.Core.Domain.FoodSource.Manual,
                    KcalPer100g = 100 + i, ProteinPer100g = 10, CarbsPer100g = 10, FatPer100g = 2,
                });
                db.Bodyweights.Add(new Plate.Core.Domain.BodyweightEntry
                {
                    UserId = userId, Date = today.AddDays(-i), WeightKg = 80m + i * 0.1m,
                });
            }
            await db.SaveChangesAsync();
        }
        var template = await phone.CreateTemplateAsync(app, "Full", "Bench press", "Barbell row", "Overhead press", "Dumbbell row", "Lat pulldown", "Dip");

        await phone.Page.SetViewportSizeAsync(390, 480);

        // 1. Settings hub -> subpage -> topbar Back keeps scroll position.
        await phone.GoAsync("/settings");
        await phone.Page.EvaluateAsync("() => window.scrollTo(0, 260)");
        var settingsY = await phone.Page.EvaluateAsync<double>("() => scrollY");
        settingsY.Should().BeGreaterThan(100);
        await phone.NavigateByAsync(() => phone.Page.Locator("a[href='/settings/general']").EvaluateAsync("el => el.click()"), "/settings/general");
        await phone.NavigateByAsync(() => phone.Page.Locator(".topbar-back").TapAsync(), "/settings");
        (await phone.Page.EvaluateAsync<double>("() => scrollY")).Should().BeApproximately(settingsY, 2, "Settings keeps scroll on topbar Back");

        // 2. Settings (scrolled) -> Your foods (scrolled) -> open item -> Back, then Save -> Back to Settings in one step.
        await phone.NavigateByAsync(() => phone.Page.Locator("a[href='/settings/foods']").EvaluateAsync("el => el.click()"), "/settings/foods");
        var ownRow = phone.Page.Locator("#own-foods a.row-link", new() { HasText = "Own food 12" });
        await ownRow.EvaluateAsync("e => window.scrollBy(0, e.getBoundingClientRect().top - 160)");
        var foodsY = await phone.Page.EvaluateAsync<double>("() => scrollY");
        foodsY.Should().BeGreaterThan(200);
        await phone.NavigateByAsync(() => ownRow.EvaluateAsync("el => el.click()"));
        await phone.NavigateByAsync(() => phone.Page.Locator(".topbar-back").TapAsync(), "/settings/foods");
        (await phone.Page.EvaluateAsync<double>("() => scrollY")).Should().BeApproximately(foodsY, 2, "Your foods keeps scroll on topbar Back");

        await phone.NavigateByAsync(() => phone.Page.Locator("#own-foods a.row-link", new() { HasText = "Own food 12" }).EvaluateAsync("el => el.click()"));
        await phone.NavigateByAsync(() => phone.Page.Locator("form[action^='/settings/foods/'] button[type=submit]").First.TapAsync(), "/settings/foods");
        (await phone.Page.EvaluateAsync<double>("() => scrollY")).Should().BeApproximately(foodsY, 2, "Your foods keeps scroll after Save");

        await phone.NavigateByAsync(() => phone.Page.Locator(".topbar-back").TapAsync(), "/settings");
        (await phone.Page.EvaluateAsync<double>("() => scrollY")).Should().BeApproximately(settingsY, 2, "Settings keeps scroll after returning from a saved subpage");

        // 3. Measurements -> open item -> Save keeps scroll position.
        await phone.GoAsync("/progress/measurements");
        var measRow = phone.Page.Locator("a.row-link[href^='/progress/measurements/']").Nth(10);
        await measRow.EvaluateAsync("e => window.scrollBy(0, e.getBoundingClientRect().top - 160)");
        var measY = await phone.Page.EvaluateAsync<double>("() => scrollY");
        measY.Should().BeGreaterThan(200);
        await phone.NavigateByAsync(() => measRow.EvaluateAsync("el => el.click()"));
        await phone.NavigateByAsync(() => phone.Page.Locator("form[action^='/progress/measurements/'] button[type=submit]").First.TapAsync(), "/progress/measurements");
        (await phone.Page.EvaluateAsync<double>("() => scrollY")).Should().BeApproximately(measY, 2, "Measurements keeps scroll after Save");

        // 4. Template editor -> Reorder -> Cancel and Done keep scroll position.
        await phone.GoAsync($"/train/templates/{template}");
        await phone.Page.EvaluateAsync("() => window.scrollTo(0, 500)");
        var templateY = await phone.Page.EvaluateAsync<double>("() => scrollY");
        templateY.Should().BeGreaterThan(300);
        await phone.Page.Locator(".topbar [data-menu-trigger]").TapAsync();
        await phone.NavigateByAsync(() => phone.Page.Locator($".topbar .menu a[href='/train/templates/{template}/reorder']").TapAsync());
        await phone.NavigateByAsync(() => phone.Page.Locator(".topbar-back").TapAsync(), $"/train/templates/{template}");
        (await phone.Page.EvaluateAsync<double>("() => scrollY")).Should().BeApproximately(templateY, 2, "Template keeps scroll after Reorder Cancel");

        await phone.Page.Locator(".topbar [data-menu-trigger]").TapAsync();
        await phone.NavigateByAsync(() => phone.Page.Locator($".topbar .menu a[href='/train/templates/{template}/reorder']").TapAsync());
        await phone.NavigateByAsync(() => phone.Page.Locator("form[data-reorder] button[type=submit]").TapAsync(), $"/train/templates/{template}");
        (await phone.Page.EvaluateAsync<double>("() => scrollY")).Should().BeApproximately(templateY, 2, "Template keeps scroll after Reorder Done");

        phone.ShouldHaveNoErrors();
    }
}
