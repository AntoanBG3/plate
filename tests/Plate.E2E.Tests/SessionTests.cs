using Microsoft.EntityFrameworkCore;
using FluentAssertions;
using Microsoft.Playwright;

namespace Plate.E2E.Tests;

/// <summary>The active workout screen (SPEC 7 Train, Phase 11).</summary>
public class SessionTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    private static ILocator Rows(IPage page, int card = 0) => page.Locator(".exercise").Nth(card).Locator(".rows.working .set-row");

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task Editing_a_logged_set_saves_without_tapping_the_check_again(string browser)
    {
        await using var phone = await app.SignedInPhoneAsync(browser);
        var template = await phone.CreateTemplateAsync(app, "Upper", "Bench press");
        await phone.StartSessionAsync(template);

        await phone.LogSetAsync(Rows(phone.Page).First, "60", "10");
        await Rows(phone.Page).First.And(phone.Page.Locator(".set-row.done")).WaitForAsync();

        await Rows(phone.Page).First.Locator("input[name=weightKg]").FillAsync("62.5");
        await phone.Page.Locator(".large-title").TapAsync(); // moves focus away, as tapping elsewhere does on a phone
        await phone.Page.Locator(".set-row.done.is-saved").WaitForAsync(new() { Timeout = 5_000 });

        await phone.GoAsync(phone.Page.Url);
        (await Rows(phone.Page).First.Locator("input[name=weightKg]").InputValueAsync()).Should().Be("62.5");
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task Clearing_a_logged_set_and_leaving_keeps_its_saved_weight()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        var template = await phone.CreateTemplateAsync(app, "Upper", "Bench press");
        await phone.StartSessionAsync(template);
        var session = phone.Page.Url;

        await phone.LogSetAsync(Rows(phone.Page).First, "60", "10");
        var weight = phone.Page.Locator("form[data-edit-set] [name=weightKg]").First;
        await weight.FillAsync("");
        await phone.NavigateByAsync(() => phone.TapAsync(".tabbar a[href='/train']"), "/train");

        await phone.GoAsync(session);
        (await weight.InputValueAsync()).Should().Be("60");
    }

    private static ILocator Warmups(IPage page, int card = 0) => page.Locator(".exercise").Nth(card).Locator(".rows.warmups .set-row");

    [Fact]
    public async Task Added_rows_and_values_typed_into_them_survive_a_reload()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        var template = await phone.CreateTemplateAsync(app, "Upper", "Bench press");
        await phone.StartSessionAsync(template);
        (await Rows(phone.Page).CountAsync()).Should().Be(3);

        await phone.TapAsync(".exercise .ex-actions [data-add-slot='working']");
        await Rows(phone.Page).Nth(3).WaitForAsync();
        await phone.TapAsync(".exercise .ex-actions [data-add-slot='warmup']");
        await Warmups(phone.Page).First.WaitForAsync();
        await Rows(phone.Page).Nth(1).Locator("input[name=weightKg]").FillAsync("70");

        await phone.GoAsync(phone.Page.Url);
        (await Rows(phone.Page).CountAsync()).Should().Be(4);
        (await Warmups(phone.Page).CountAsync()).Should().Be(1);
        (await Rows(phone.Page).Nth(1).Locator("input[name=weightKg]").InputValueAsync()).Should().Be("70");
        phone.ShouldHaveNoErrors();
    }

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task An_empty_row_can_be_swiped_away_and_stays_gone(string browser)
    {
        await using var phone = await app.SignedInPhoneAsync(browser);
        var template = await phone.CreateTemplateAsync(app, "Upper", "Bench press");
        await phone.StartSessionAsync(template);

        await phone.SwipeLeftAsync(Rows(phone.Page).Nth(2).Locator(".set-n"), 200);
        await Rows(phone.Page).Nth(2).Locator(".set-delete").TapAsync();
        await phone.Page.WaitForFunctionAsync("() => document.querySelectorAll('.exercise .rows.working .set-row').length === 2");

        await phone.GoAsync(phone.Page.Url);
        (await Rows(phone.Page).CountAsync()).Should().Be(2);
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task Set_numbers_stay_consecutive_after_a_set_is_deleted()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        var template = await phone.CreateTemplateAsync(app, "Upper", "Bench press");
        await phone.StartSessionAsync(template);
        await phone.LogSetAsync(Rows(phone.Page).Nth(0), "60", "10");
        await phone.Page.Locator(".rows.working .set-row.done").Nth(0).WaitForAsync();
        await phone.LogSetAsync(Rows(phone.Page).Nth(1), "60", "9");
        await phone.Page.Locator(".rows.working .set-row.done").Nth(1).WaitForAsync();

        await phone.SwipeLeftAsync(Rows(phone.Page).Nth(1).Locator(".set-n"), 200);
        await Rows(phone.Page).Nth(1).Locator(".set-delete").TapAsync();
        await phone.Page.WaitForFunctionAsync("() => document.querySelectorAll('.rows.working .set-row.done').length === 1");

        var numbers = await Rows(phone.Page).Locator(".set-n").AllInnerTextsAsync();
        numbers.Select(n => n.Trim()).Should().Equal("1", "2", "3");
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task Without_a_suggestion_the_next_rows_start_from_the_last_set_logged()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        var template = await phone.CreateTemplateAsync(app, "Upper", "Bench press");
        await phone.StartSessionAsync(template);
        (await Rows(phone.Page).Nth(1).Locator("input[name=weightKg]").GetAttributeAsync("placeholder")).Should().BeEmpty("a first-ever exercise has no suggestion");

        await phone.LogSetAsync(Rows(phone.Page).First, "60", "10");
        (await Rows(phone.Page).Nth(1).Locator("input[name=weightKg]").GetAttributeAsync("placeholder")).Should().Be("60");
        (await Rows(phone.Page).Nth(2).Locator("input[name=reps]").GetAttributeAsync("placeholder")).Should().Be("10");

        // An untouched row takes the values shown, as with a suggestion.
        await Rows(phone.Page).Nth(1).Locator(".done-btn").TapAsync();
        await phone.Page.Locator(".rows.working .set-row.done").Nth(1).WaitForAsync();
        (await Rows(phone.Page).Nth(1).Locator("input[name=weightKg]").InputValueAsync()).Should().Be("60");

        await phone.GoAsync(phone.Page.Url);
        (await Rows(phone.Page).Nth(2).Locator("input[name=weightKg]").GetAttributeAsync("placeholder")).Should().Be("60");
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task The_rest_timer_names_the_next_set_and_a_finished_exercise_hands_over_to_the_next()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        var template = await phone.CreateTemplateAsync(app, "Upper", "Bench press", "Barbell row");
        await phone.StartSessionAsync(template);
        var cards = phone.Page.Locator(".exercise");
        (await cards.Nth(1).GetAttributeAsync("class")).Should().Contain("is-folded", "one card is open at a time, the first with sets left");

        // Barbell row is opened out of order; while it has sets left, the bar names its next set and what it carries.
        await cards.Nth(1).Locator("[data-ex-toggle]").TapAsync();
        (await cards.Nth(0).GetAttributeAsync("class")).Should().Contain("is-folded");
        await phone.LogSetAsync(Rows(phone.Page, 1).First, "50", "10");
        await phone.Page.Locator("#rest-timer:not([hidden])").WaitForAsync();
        (await phone.Page.Locator("[data-rest-next-short]").TextContentAsync()).Should().Be("Set 2 · 50 × 10");
        (await phone.Page.Locator("[data-sets-progress]").TextContentAsync()).Should().Be("1 of 6 sets");
        (await cards.Nth(1).Locator("[data-ex-badge]").EvaluateAsync<double>("b => Number(getComputedStyle(b).getPropertyValue('--done'))"))
            .Should().BeApproximately(1 / 3d, .001, "the ring around the count fills by the share of the sets done");

        // Its last set: the bar names the exercise that comes next, wrapping round, and that card opens.
        await phone.Page.Locator("#rest-skip").TapAsync();
        foreach (var i in new[] { 1, 2 })
        {
            await phone.LogSetAsync(Rows(phone.Page, 1).Nth(i), "50", "10");
            await phone.Page.Locator("#rest-timer:not([hidden])").WaitForAsync();
        }

        (await phone.Page.Locator("[data-rest-next-short]").TextContentAsync()).Should().Be("Bench press");
        await phone.Page.WaitForFunctionAsync("() => document.querySelectorAll('.exercise')[1].classList.contains('is-folded') && !document.querySelectorAll('.exercise')[0].classList.contains('is-folded')");
        (await cards.Nth(1).Locator("[data-ex-summary]").TextContentAsync()).Should().Be("3 sets · 50 kg × 10, 10, 10");
        await phone.LogSetAsync(Rows(phone.Page, 0).First, "60", "10");
        await phone.Page.WaitForFunctionAsync("() => document.querySelectorAll('.rows.working .set-row.done').length === 4");
        (await phone.Page.Locator("[data-sets-progress]").TextContentAsync()).Should().Be("4 of 6 sets");
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task An_edit_still_being_typed_is_saved_when_leaving_the_page()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        var template = await phone.CreateTemplateAsync(app, "Upper", "Bench press");
        var session = await phone.StartSessionAsync(template);

        await phone.LogSetAsync(Rows(phone.Page).First, "60", "10");
        await phone.Page.Locator(".set-row.done").WaitForAsync();
        await Rows(phone.Page).First.Locator("input[name=reps]").FillAsync("11");

        // Straight to another tab, with the field still focused.
        await phone.NavigateByAsync(() => phone.TapAsync(".tabbar a[href='/today']"));
        await phone.GoAsync($"/train/sessions/{session}");
        (await Rows(phone.Page).First.Locator("input[name=reps]").InputValueAsync()).Should().Be("11");
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task An_edit_the_server_failed_to_save_is_sent_again_when_leaving_the_page()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        var template = await phone.CreateTemplateAsync(app, "Upper", "Bench press");
        var session = await phone.StartSessionAsync(template);
        await phone.LogSetAsync(Rows(phone.Page).First, "60", "10");
        await phone.Page.Locator(".set-row.done").WaitForAsync();

        await phone.Page.RouteAsync("**/train/sets/**", route => route.FulfillAsync(new() { Status = 503 }), new() { Times = 1 });
        await Rows(phone.Page).First.Locator("input[name=reps]").FillAsync("11");
        await phone.Page.Locator(".large-title").TapAsync();
        await phone.Page.Locator(".set-row.is-unsaved").WaitForAsync();

        await phone.NavigateByAsync(() => phone.TapAsync(".tabbar a[href='/today']"));
        await phone.GoAsync($"/train/sessions/{session}");
        (await Rows(phone.Page).First.Locator("input[name=reps]").InputValueAsync()).Should().Be("11");
    }

    [Fact]
    public async Task An_edit_refused_with_the_error_page_shows_no_markup()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        var template = await phone.CreateTemplateAsync(app, "Upper", "Bench press");
        await phone.StartSessionAsync(template);
        await phone.LogSetAsync(Rows(phone.Page).First, "60", "10");
        await phone.Page.Locator(".set-row.done").WaitForAsync();

        // What a stale antiforgery token gets.
        await phone.Page.RouteAsync("**/train/sets/**", route => route.FulfillAsync(new() { Status = 400, ContentType = "text/html; charset=utf-8", Body = "<!DOCTYPE html><p>Error" }), new() { Times = 1 });
        await Rows(phone.Page).First.Locator("input[name=reps]").FillAsync("11");
        await phone.Page.Locator(".large-title").TapAsync();

        var message = phone.Page.GetByText("Something went wrong (400)").First;
        await message.WaitForAsync();
        (await phone.Page.GetByText("DOCTYPE").CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Timer_cleanup_keeps_plates_open()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        var template = await phone.CreateTemplateAsync(app, "Audit timer", "Bench press");
        await phone.StartSessionAsync(template);
        await phone.LogSetAsync(phone.Page.Locator(".rows.working form[data-log-set]").First, "60", "8");
        await phone.Page.Locator(".rows.working form.done").First.WaitForAsync();
        await phone.Page.Locator("[data-sheet-open='rest-sheet']").TapAsync();
        await phone.Page.EvaluateAsync("() => document.querySelector('[data-sheet-open=plates-sheet]').click()");
        await phone.Page.Locator("#plates-sheet .sheet-close").WaitForAsync();
        await phone.Page.EvaluateAsync("() => { const k = Object.keys(localStorage).find(k => k.startsWith('gym.restTimer.v2.')); const state = JSON.parse(localStorage[k]); state.end = Date.now() - 5000; localStorage[k] = JSON.stringify(state); }");
        await phone.Page.WaitForFunctionAsync("() => document.querySelector('#rest-timer').hidden", null, new() { Timeout = 4000 });
        (await phone.Page.EvaluateAsync<bool>("() => document.body.classList.contains('sheet-open') && !document.querySelector('#plates-sheet').hidden")).Should().BeTrue();
        await phone.Page.Keyboard.PressAsync("Escape");
        (await phone.Page.EvaluateAsync<bool>("() => !document.body.classList.contains('sheet-open')")).Should().BeTrue();
    }

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task Rest_timer_updates_bar_once_a_second_and_animates_only_while_rest_sheet_is_open(string browser)
    {
        await using var phone = await app.SignedInPhoneAsync(browser);
        var template = await phone.CreateTemplateAsync(app, "Upper", "Bench press");
        await phone.StartSessionAsync(template);
        await phone.LogSetAsync(Rows(phone.Page).First, "60", "10");
        await phone.Page.Locator("#rest-timer:not([hidden])").WaitForAsync();

        // While the rest sheet is closed, the docked bar updates once per second rather than rewriting DOM every frame.
        var barWindow = await phone.Page.EvaluateAsync<int[]>("""
            () => new Promise((resolve) => {
                let textWrites = 0;
                let ringWrites = 0;
                const time = document.getElementById("rest-time");
                const ring = document.querySelector("#rest-timer [data-rest-ring]");
                const mo1 = new MutationObserver(() => { textWrites++; });
                const mo2 = new MutationObserver(() => { ringWrites++; });
                mo1.observe(time, { childList: true, characterData: true, subtree: true });
                mo2.observe(ring, { attributes: true, attributeFilter: ["style"] });
                setTimeout(() => { mo1.disconnect(); mo2.disconnect(); resolve([textWrites, ringWrites]); }, 1300);
            })
            """);
        barWindow[0].Should().BeInRange(1, 4, "bar text should update once per second while counting down");
        barWindow[1].Should().BeInRange(1, 4, "bar ring should update once per second while the rest sheet is closed");

        // Opening the full-screen rest sheet animates its large ring across frames without hammering the bar behind it.
        await phone.Page.Locator("[data-sheet-open='rest-sheet']").TapAsync();
        await phone.Page.Locator("#rest-sheet:not([hidden])").WaitForAsync();
        var sheetWindow = await phone.Page.EvaluateAsync<int[]>("""
            () => new Promise((resolve) => {
                let bigRingWrites = 0;
                let barRingWrites = 0;
                let bigTextWrites = 0;
                const bigRing = document.querySelector("#rest-sheet [data-rest-ring]");
                const barRing = document.querySelector("#rest-timer [data-rest-ring]");
                const bigTime = document.querySelector("#rest-sheet [data-rest-time]");
                const done = () => {
                    moBig.disconnect();
                    moBar.disconnect();
                    moText.disconnect();
                    resolve([bigRingWrites, barRingWrites, bigTextWrites]);
                };
                const timer = setTimeout(done, 1500);
                const moBig = new MutationObserver(() => {
                    bigRingWrites++;
                    if (bigRingWrites >= 6) {
                        clearTimeout(timer);
                        done();
                    }
                });
                const moBar = new MutationObserver(() => { barRingWrites++; });
                const moText = new MutationObserver(() => { bigTextWrites++; });
                moBig.observe(bigRing, { attributes: true, attributeFilter: ["style"] });
                moBar.observe(barRing, { attributes: true, attributeFilter: ["style"] });
                moText.observe(bigTime, { childList: true, characterData: true, subtree: true });
            })
            """);
        sheetWindow[0].Should().BeGreaterThanOrEqualTo(6, "the full-screen rest ring should animate smoothly across frames");
        sheetWindow[1].Should().BeLessThanOrEqualTo(2, "the bar ring behind the open sheet should only update when the second changes");
        sheetWindow[2].Should().BeLessThanOrEqualTo(2, "the countdown text should not be rewritten on every frame");

        // Closing the sheet leaves +30 s and Skip working immediately.
        await phone.Page.Locator("#rest-sheet [data-sheet-close]").TapAsync();
        await phone.Page.Locator("#rest-sheet").WaitForAsync(new() { State = WaitForSelectorState.Hidden });
        var beforeAdd = await phone.Page.Locator("#rest-time").TextContentAsync();
        await phone.Page.Locator("#rest-add").TapAsync();
        var afterAdd = await phone.Page.Locator("#rest-time").TextContentAsync();
        afterAdd.Should().NotBe(beforeAdd);
        await phone.Page.Locator("#rest-skip").TapAsync();
        await phone.Page.Locator("#rest-timer").WaitForAsync(new() { State = WaitForSelectorState.Hidden });
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task A_typed_set_still_waiting_to_send_keeps_its_row_after_a_reload()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        var template = await phone.CreateTemplateAsync(app, "Upper", "Bench press");
        await phone.StartSessionAsync(template);
        await phone.Page.RouteAsync("**/train/sets**", route => route.AbortAsync());

        await phone.LogSetAsync(Rows(phone.Page).First, "60", "8");
        await phone.Page.Locator("#queue-status").WaitForAsync();
        await phone.GoAsync(phone.Page.Url);

        (await Rows(phone.Page).First.GetAttributeAsync("class")).Should().Contain("pending");
        (await Rows(phone.Page).Nth(1).Locator("input[name=weightKg]").InputValueAsync()).Should().BeEmpty("the set is shown once");
        (await phone.Page.Locator(".set-row.pending").CountAsync()).Should().Be(1);
    }

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task A_set_logged_offline_is_kept_and_sent_once_when_back_online(string browser)
    {
        await using var phone = await app.SignedInPhoneAsync(browser);
        var template = await phone.CreateTemplateAsync(app, "Upper", "Bench press");
        var session = await phone.StartSessionAsync(template);

        await phone.Page.Context.SetOfflineAsync(true);
        await phone.LogSetAsync(phone.Page.Locator(".rows.working .set-row").First, "60", "10");
        var status = phone.Page.Locator("#queue-status");
        await status.WaitForAsync();
        (await status.InnerTextAsync()).Should().Contain("1 set is saved on this phone");

        // Back online: the queue sends by itself, once.
        await phone.Page.Context.SetOfflineAsync(false);
        await phone.Page.EvaluateAsync("() => window.dispatchEvent(new Event('online'))");
        await status.WaitForAsync(new() { State = Microsoft.Playwright.WaitForSelectorState.Hidden });
        await phone.GoAsync($"/train/sessions/{session}");
        (await phone.Page.Locator(".set-row.done").CountAsync()).Should().Be(1);

        await using var db = app.Db.CreateContext(await app.UserIdAsync(phone));
        var sets = await db.Sets.Where(x => x.SessionExercise.SessionId == session).ToListAsync();
        sets.Should().ContainSingle().Which.WeightKg.Should().Be(60);
    }

    /// <summary>
    /// The menu is longer than a card with few sets. Playwright scrolls inside a box that clips, which a finger can't, so
    /// this asks what is really under the middle of each row, with the menu's button at the top of the screen, in its
    /// middle and near the tab bar, and the rest timer running. Nothing has to be scrolled to.
    /// </summary>
    [Theory]
    [InlineData(E2EFixture.Chromium, 320)]
    [InlineData(E2EFixture.WebKit, 390)]
    public async Task Every_row_of_an_exercises_menu_is_in_reach(string browser, int width)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, width: width);
        var page = phone.Page;
        await phone.StartSessionAsync(await phone.CreateTemplateAsync(app, "Arms", "Barbell curl", "Hammer curl", "Lateral raise", "Push-up", "Squat", "Bench press"));
        var card = page.Locator(".exercise").Nth(2);
        await card.Locator("[data-ex-toggle]").TapAsync();
        await phone.LogSetAsync(card.Locator(".rows.working .set-row").First, "8", "12");
        await page.Locator("#rest-timer:not([hidden])").WaitForAsync();
        var trigger = card.Locator("[data-menu-trigger]");
        // Room to bring the button to any height.
        await page.EvaluateAsync("document.getElementById('main').style.paddingBlock = '100vh'");
        foreach (var height in new[] { 70, 400, 740 })
        {
            await trigger.EvaluateAsync("(e, y) => window.scrollTo({ top: e.getBoundingClientRect().top + scrollY - y, behavior: 'instant' })", height);
            await trigger.EvaluateAsync("e => e.click()");
            await card.Locator(".menu.is-open").WaitForAsync();
            await phone.AnimationsDoneAsync(".menu.is-open");
            var hidden = await card.Locator(".menu").EvaluateAsync<string[]>("""
                menu => [...menu.querySelectorAll("[role=menuitem]")].filter(item => {
                    const r = item.getBoundingClientRect();
                    return !item.contains(document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2));
                }).map(item => item.textContent.trim())
                """);
            hidden.Should().BeEmpty($"the button is {height} px from the top");
            await trigger.EvaluateAsync("e => e.click()");
        }
    }

    /// <summary>
    /// SPEC 7: an exercise swapped after sets are logged keeps them, the new one gets the sets left, and a set still
    /// waiting on the phone is sent before the picker opens, so it is never saved under the new exercise.
    /// </summary>
    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task Swapping_mid_exercise_keeps_the_sets_already_logged_including_one_still_waiting(string browser)
    {
        await using var phone = await app.SignedInPhoneAsync(browser);
        var template = await phone.CreateTemplateAsync(app, "Upper", "Bench press", "Barbell row");
        var session = await phone.StartSessionAsync(template);
        await phone.LogSetAsync(Rows(phone.Page).First, "60", "10");
        await phone.Page.WaitForFunctionAsync("() => document.querySelectorAll('.rows.working .set-row.done').length === 1");

        await phone.Page.Context.SetOfflineAsync(true);
        await phone.LogSetAsync(Rows(phone.Page).Nth(1), "60", "8");
        await phone.Page.Locator("#queue-status").WaitForAsync();
        var bench = phone.Page.Locator(".exercise").First;
        await bench.Locator("[data-menu-trigger]").TapAsync();
        await bench.Locator("a[data-swap-exercise]").TapAsync();
        await phone.Page.Locator(".toast", new() { HasText = "Try swapping again when you have signal" }).WaitForAsync();
        phone.Page.Url.Should().EndWith($"/train/sessions/{session}", "the picker waits for the set");

        await phone.Page.Context.SetOfflineAsync(false);
        await phone.Page.Keyboard.PressAsync("Escape");
        await phone.GoAsync($"/train/sessions/{session}");
        await bench.Locator("[data-menu-trigger]").TapAsync();
        await phone.NavigateByAsync(() => bench.Locator("a[data-swap-exercise]").TapAsync());
        phone.Page.Url.Should().Contain("/swap");
        await phone.NavigateByAsync(() => phone.Page.Locator("form.row button[type=submit]", new() { HasText = "Incline dumbbell press" }).TapAsync());

        (await phone.Page.Locator(".exercise .ex-name").AllTextContentsAsync()).Select(n => n.Trim())
            .Should().Equal("Bench press", "Incline dumbbell press", "Barbell row");
        var cards = phone.Page.Locator(".exercise");
        (await cards.Nth(1).GetAttributeAsync("class")).Should().NotContain("is-folded", "the new exercise opens");
        (await Rows(phone.Page, 1).CountAsync()).Should().Be(1, "three planned, two done on the bench");
        (await cards.Nth(0).Locator("[data-ex-summary]").TextContentAsync()).Should().Be("2 sets · 60 kg × 10, 8");

        await using var db = app.Db.CreateContext(await app.UserIdAsync(phone));
        var sets = await db.Sets.Where(x => x.SessionExercise.SessionId == session).Select(x => new { x.SessionExercise.Exercise.Name, x.Reps }).ToListAsync();
        sets.Select(x => (x.Name, x.Reps)).Should().BeEquivalentTo([("Bench press", 10), ("Bench press", 8)]);
    }

    [Fact]
    public async Task A_stalled_set_acknowledgement_times_out_and_replays_without_a_duplicate()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        var template = await phone.CreateTemplateAsync(app, "Upper", "Bench press");
        var session = await phone.StartSessionAsync(template);
        await phone.Page.Clock.InstallAsync();
        await phone.Page.EvaluateAsync("""
            () => {
                const original = window.fetch;
                window.__setAttempts = [];
                window.fetch = async (url, options) => {
                    if (url !== "/train/sets") return original(url, options);
                    window.__setAttempts.push(new URLSearchParams(options.body).get("clientId"));
                    const first = window.__setAttempts.length === 1;
                    const response = await original(url, options);
                    if (!first) return response;
                    // The real server has saved the set, but its acknowledgement never reaches the queue.
                    window.__setSaved = true;
                    return new Promise((_, reject) => {
                        options.signal?.addEventListener("abort", () => {
                            window.__setAborted = true;
                            reject(new DOMException("Timed out", "AbortError"));
                        }, { once: true });
                    });
                };
            }
            """);

        await phone.LogSetAsync(phone.Page.Locator(".rows.working .set-row").First, "60", "10");
        await phone.Page.WaitForFunctionAsync("() => window.__setSaved === true");
        // The banner waits 1.5 s while online, so a set that is sent straight away never shows it.
        (await phone.Page.Locator("#queue-status").IsHiddenAsync()).Should().BeTrue();
        await phone.Page.Clock.FastForwardAsync(1_500);
        (await phone.Page.Locator("#queue-status").InnerTextAsync()).Should().Contain("1 set is saved on this phone");
        // At 3 s the hedged retry fires with the same ClientId, succeeds, and aborts the stalled attempt.
        await phone.Page.Clock.FastForwardAsync(1_500);
        await phone.Page.WaitForFunctionAsync("() => window.__setAborted === true");
        await phone.Page.Locator("#queue-status").WaitForAsync(new() { State = Microsoft.Playwright.WaitForSelectorState.Hidden });

        var attempts = await phone.Page.EvaluateAsync<string[]>("window.__setAttempts");
        attempts.Should().HaveCount(2);
        attempts.Distinct().Should().ContainSingle();
        await using var db = app.Db.CreateContext(await app.UserIdAsync(phone));
        var sets = await db.Sets.Where(x => x.SessionExercise.SessionId == session).ToListAsync();
        sets.Should().ContainSingle().Which.ClientId.ToString().Should().Be(attempts[0]);
        (await phone.Page.Locator(".set-row.done").CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Multiple_sets_logged_offline_send_together_in_one_batch_when_back_online()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        var template = await phone.CreateTemplateAsync(app, "Upper", "Bench press");
        var session = await phone.StartSessionAsync(template);

        await phone.Page.Context.SetOfflineAsync(true);
        await phone.LogSetAsync(Rows(phone.Page).Nth(0), "60", "10");
        await phone.LogSetAsync(Rows(phone.Page).Nth(1), "62.5", "8");
        await phone.LogSetAsync(Rows(phone.Page).Nth(2), "65", "6");
        var status = phone.Page.Locator("#queue-status");
        await status.WaitForAsync();
        (await status.InnerTextAsync()).Should().Contain("3 sets are saved on this phone");

        phone.Requests.Clear();
        await phone.Page.Context.SetOfflineAsync(false);
        await phone.Page.EvaluateAsync("() => window.dispatchEvent(new Event('online'))");
        await status.WaitForAsync(new() { State = Microsoft.Playwright.WaitForSelectorState.Hidden });
        await phone.Page.WaitForFunctionAsync("() => document.querySelectorAll('.rows.working .set-row.done').length === 3");

        phone.Requests.Count(r => r == "POST /train/sets/batch").Should().Be(1);
        phone.Requests.Count(r => r == "POST /train/sets").Should().Be(0);
        await using var db = app.Db.CreateContext(await app.UserIdAsync(phone));
        var sets = await db.Sets.Where(x => x.SessionExercise.SessionId == session).OrderBy(x => x.SetNumber).ToListAsync();
        sets.Select(s => (s.WeightKg, s.Reps)).Should().Equal((60m, 10), (62.5m, 8), (65m, 6));
    }
}
