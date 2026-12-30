using FluentAssertions;
using FluentAssertions.Execution;
using Microsoft.EntityFrameworkCore;
using Plate.Core.Domain;
using Plate.Core.Time;

namespace Plate.E2E.Tests;

/// <summary>Layout at phone widths (390 and 320 px): things that must never overlap or overflow (Phase 11).</summary>
public class LayoutTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    private const string LongName = "Upper A — heavy pressing and rowing day with extra arm work";

    [Theory]
    [InlineData(E2EFixture.WebKit, 320, true)]
    [InlineData(E2EFixture.Chromium, 390, false)]
    public async Task The_check_in_dismissal_fits_the_message_and_keeps_a_full_tap_target(string browser, int width, bool bulgarian)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, width);
        await phone.WithTargetsAsync(app, bulgarian);
        var id = await app.UserIdAsync(phone);
        var today = UserClock.Today(DateTimeOffset.UtcNow, UserProfile.DefaultTimeZoneId);
        await using var db = app.Db.CreateContext(id);
        var profile = await db.Profiles.SingleAsync();
        (profile.Goal, profile.TargetRatePercentPerWeek) = (Goal.Cut, 0.5m);
        for (var day = 1; day <= 7; day++)
        {
            db.FoodLog.Add(new() { UserId = id, Date = today.AddDays(-day), Description = "Lunch", Kcal = 2000, ProteinG = 90 });
        }
        await db.SaveChangesAsync();

        await phone.FitsAsync("/today", ".check-in button");
        var message = phone.Page.Locator(".check-in .subhead");
        var dismiss = phone.Page.Locator("form[action='/today/cut/dismiss'] button");
        const string fontSize = "el => parseFloat(getComputedStyle(el).fontSize)";
        (await dismiss.EvaluateAsync<double>(fontSize)).Should().BeLessThanOrEqualTo(await message.EvaluateAsync<double>(fontSize));
        var textLeft = await dismiss.EvaluateAsync<double>("""
            el => {
                const range = document.createRange();
                range.selectNodeContents(el);
                return range.getBoundingClientRect().left;
            }
            """);
        textLeft.Should().BeApproximately((await Phone.BoxAsync(message)).X, 1);
        await phone.NavigateByAsync(() => dismiss.TapAsync(), "/today");
        (await dismiss.CountAsync()).Should().Be(0);
    }

    private static async Task TopbarFitsAsync(Phone phone, string where)
    {
        // Both keep their place in the bar whether or not the title is showing yet (it fades in once scrolled).
        await phone.Page.EvaluateAsync("() => window.scrollTo(0, 400)");
        // motion.js compacts the bar from an IntersectionObserver, which reports after the scroll. Measured before it
        // ran, the back label could be boxed in the wide layout and the title in the compact one, a pairing never on
        // screen (2026-11-24: 3 of 6 runs at 320 px in Bulgarian). Wait for the bar to match the scroll first.
        await phone.Page.WaitForFunctionAsync("""
            () => {
              const bar = document.querySelector('[data-topbar]');
              const title = document.querySelector('.large-title');
              return !title || bar.classList.contains('is-compact') === (title.getBoundingClientRect().bottom < bar.offsetHeight);
            }
            """);
        await phone.AnimationsDoneAsync(".topbar");
        var back = await Phone.BoxAsync(phone.Page.Locator(".topbar-back"));
        var title = await Phone.BoxAsync(phone.Page.Locator(".topbar-title"));
        Phone.Overlap(back, title).Should().BeFalse($"the back label and the title overlap on {where}");
        var width = phone.Page.ViewportSize!.Width;
        (back.X + back.Width).Should().BeLessThanOrEqualTo(width);
        (title.X + title.Width).Should().BeLessThanOrEqualTo(width);
    }

    [Theory]
    [InlineData(E2EFixture.WebKit, 320)]
    public async Task A_long_title_never_runs_into_the_back_label(string browser, int width)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, width);
        var template = await phone.CreateTemplateAsync(app, LongName, "Bench press", "Barbell row", "Overhead press");
        await phone.GoAsync($"/train/templates/{template}");
        await TopbarFitsAsync(phone, "the template editor");

        var session = await phone.StartSessionAsync(template);
        await phone.GoAsync(new Uri(await phone.PostAsync($"/train/sessions/{session}/finish")).PathAndQuery);
        await TopbarFitsAsync(phone, "the summary");
        phone.ShouldHaveNoErrors();
    }

    // Settings is a hub of rows that each open one page (SPEC 7); every page fits a phone.
    [Theory]
    [InlineData(E2EFixture.Chromium, 320, true)]
    public async Task Settings_pages_open_from_the_hub_and_fit_the_phone(string browser, int width, bool bulgarian)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, width);
        await phone.WithTargetsAsync(app, bulgarian);
        await phone.GoAsync("/settings");

        var rows = await phone.Page.EvaluateAsync<double[]>("() => [...document.querySelectorAll('main .row-link')].map((r) => r.getBoundingClientRect().height)");
        rows.Should().NotBeEmpty().And.OnlyContain(h => h >= 44, "every row is a full touch target");

        foreach (var page in new[] { "profile", "goal", "training", "general", "notifications", "security", "install" })
        {
            await phone.NavigateByAsync(() => phone.Page.Locator($"main a[href='/settings/{page}']").TapAsync());
            var overflow = await phone.Page.EvaluateAsync<double>("() => document.documentElement.scrollWidth - window.innerWidth");
            overflow.Should().BeLessThanOrEqualTo(0, $"/settings/{page} does not scroll sideways");
            await TopbarFitsAsync(phone, $"/settings/{page}");
            await phone.NavigateByAsync(() => phone.Page.Locator(".topbar-back").TapAsync());
            new Uri(phone.Page.Url).AbsolutePath.Should().Be("/settings");
        }

        phone.ShouldHaveNoErrors();
    }

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task Decimals_show_with_a_dot_under_a_Bulgarian_locale_and_a_typed_comma_is_kept_right(string browser)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, locale: "bg-BG");
        var template = await phone.CreateTemplateAsync(app, "Upper", "Bench press");
        await phone.StartSessionAsync(template);
        await phone.LogSetAsync(phone.Page.Locator(".rows.working .set-row").First, "62,5", "10");
        await phone.Page.Locator(".set-row.done").WaitForAsync();

        (await phone.Page.Locator(".set-row.done input[name=weightKg]").InputValueAsync()).Should().Be("62.5");
        (await phone.Page.Locator(".set-row.done input[name=weightKg]").GetAttributeAsync("type")).Should().Be("text",
            "a number input shows the device's decimal comma, unlike the rest of the app");
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task Meal_kcal_line_up_and_an_empty_meal_offers_the_day_before()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium, width: 390);
        await phone.WithTargetsAsync(app, bulgarian: true);
        await using (var sys = app.Db.CreateContext(null))
        {
            var userId = sys.Users.Where(u => u.Email == phone.Email).Select(u => u.Id).Single();
            var today = Plate.Core.Time.UserClock.Today(DateTimeOffset.UtcNow, Plate.Core.Domain.UserProfile.DefaultTimeZoneId);
            await using var db = app.Db.CreateContext(userId);
            Plate.Core.Domain.FoodLogEntry Entry(DateOnly date, Plate.Core.Domain.Meal meal, string name, decimal kcal) => new()
            {
                UserId = userId, Date = date, Meal = meal, Description = name, Grams = 150, Kcal = kcal, ProteinG = 0.4m, CarbsG = 20.7m, FatG = 0.3m,
                Source = Plate.Core.Domain.EntrySource.Manual, CreatedAt = DateTimeOffset.UtcNow,
            };
            db.FoodLog.AddRange(Entry(today.AddDays(-1), Plate.Core.Domain.Meal.Snack, "Apple", 78), Entry(today, Plate.Core.Domain.Meal.Lunch, "Rice", 1234));
            await db.SaveChangesAsync();
        }

        await phone.GoAsync("/food");
        // The + is on every meal, so the meal's kcal and each food's kcal end at the same x.
        var rights = await phone.Page.EvaluateAsync<double[]>("() => [...document.querySelectorAll('.fd-meal-kcal, .fd-entry-kcal')].map((e) => e.getBoundingClientRect().right)");
        rights.Should().HaveCount(2);
        Math.Abs(rights[0] - rights[1]).Should().BeLessThan(1);
        var add = await Phone.BoxAsync(phone.Page.Locator("#meal-snack .fd-add"));
        add.Height.Should().BeGreaterThanOrEqualTo(44, "full touch target height");

        var snack = phone.Page.Locator("#meal-snack");
        (await snack.Locator(".fd-meta").InnerTextAsync()).Should().Be("Вчера 78\u00a0ккал");
        await snack.Locator(".fd-add").TapAsync();
        var copy = phone.Page.Locator("#add-sheet-snack .fd-copy");
        (await copy.InnerTextAsync()).Should().Contain("Копирай вчерашните междинни хранения").And.Contain("Apple · 78\u00a0ккал");
        (await phone.Page.Locator("#add-sheet-lunch .fd-copy").CountAsync()).Should().Be(0, "lunch has food today");

        // Copying from another day: the latest snacks first, and a chosen day lists all its meals.
        await phone.Page.Locator("#add-sheet-snack").GetByText("Копирай от друг ден").TapAsync();
        var meals = phone.Page.Locator("#copy-meals .fd-copy-row");
        await meals.First.WaitForAsync();
        (await meals.InnerTextAsync()).Should().Contain("Вчера").And.Contain("Apple");
        (await Phone.BoxAsync(meals.First)).Height.Should().BeGreaterThanOrEqualTo(44);
        var isoToday = Plate.Core.Time.UserClock.Today(DateTimeOffset.UtcNow, Plate.Core.Domain.UserProfile.DefaultTimeZoneId).ToString("yyyy-MM-dd");
        // An iPhone draws an empty date field blank, so a word stands in for it, with the whole field under it to tap.
        var choose = phone.Page.Locator(".date-choice > span");
        (await choose.InnerTextAsync()).Should().Be("Избери");
        var date = await Phone.BoxAsync(phone.Page.Locator("#copy-from"));
        date.Width.Should().BeGreaterThanOrEqualTo(90);
        date.Height.Should().BeGreaterThanOrEqualTo(44);
        await phone.Page.Locator("#copy-from").FillAsync(isoToday);
        (await choose.IsVisibleAsync()).Should().BeFalse();
        await phone.Page.Locator("#copy-meals .fd-copy-row", new() { HasText = "Обяд" }).TapAsync();
        await phone.Page.Locator("#meal-snack .fd-entry", new() { HasText = "Rice" }).WaitForAsync();
        phone.ShouldHaveNoErrors();
    }

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task At_320_px_a_foods_name_leaves_its_label_free_and_a_barcode_shows_whole(string browser)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, 320, "bg-BG");
        await phone.WithTargetsAsync(app, bulgarian: true);
        var userId = await app.UserIdAsync(phone);
        var food = new FoodItem
        {
            Name = "Кисело мляко с дълго име от млекарницата в квартала", Barcode = "3800012345678", OwnerUserId = userId, AddedByUserId = userId,
            Source = FoodSource.Manual, KcalPer100g = 62, ProteinPer100g = 3, CarbsPer100g = 4, FatPer100g = 4,
        };
        var entry = new FoodLogEntry
        {
            UserId = userId, Date = DateOnly.FromDateTime(DateTime.UtcNow), Meal = Meal.Lunch, Description = "Кисело мляко", FoodItem = food,
            Grams = 100, Kcal = 62, ProteinG = 3, CarbsG = 4, FatG = 4, Source = EntrySource.Search, CreatedAt = DateTimeOffset.UtcNow,
        };
        await using (var db = app.Db.CreateContext(userId))
        {
            db.FoodLog.Add(entry);
            await db.SaveChangesAsync();
        }

        // Both are measured before either fails the test.
        using var both = new AssertionScope();
        const string cut = "e => e.scrollWidth - e.clientWidth";
        await phone.GoAsync($"/food/entries/{entry.Id}");
        (await phone.Page.Locator("[data-change-food] .row-main").EvaluateAsync<int>(cut)).Should().BeLessThanOrEqualTo(0, "the label isn't squeezed under the name");
        (await phone.Page.Locator("[data-change-food] .row-value").InnerTextAsync()).Should().Contain("Кисело");

        await phone.GoAsync($"/settings/foods/{food.Id}");
        (await phone.Page.InputValueAsync("#barcode")).Should().Be("3800012345678");
        (await phone.Page.Locator("#barcode").EvaluateAsync<int>(cut)).Should().BeLessThanOrEqualTo(0, "all 13 digits show");
        (await phone.Page.EvaluateAsync<int>("() => document.documentElement.scrollWidth - window.innerWidth")).Should().BeLessThanOrEqualTo(0);
        phone.ShouldHaveNoErrors();
    }

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task What_stands_beside_a_name_or_a_number_is_level_with_it(string browser)
    {
        await using var phone = await app.SignedInPhoneAsync(browser);
        await phone.WithTargetsAsync(app, bulgarian: true);

        // The mean has its deviation on a second line; the median beside it hasn't.
        await using (var db = app.Db.CreateContext(null))
        {
            var today = DateOnly.ParseExact(Workouts.Today, "yyyy-MM-dd");
            var id = await app.UserIdAsync(phone);
            db.Bodyweights.AddRange(Enumerable.Range(1, 3).Select(i => new BodyweightEntry { UserId = id, Date = today.AddDays(-i), WeightKg = 80 + i }));
            await db.SaveChangesAsync();
        }

        await phone.GoAsync("/progress/report");
        var tops = await phone.Page.EvaluateAsync<double[]>("""
            () => [...document.querySelector("[data-statistics] tbody tr:has(td .row-sub)").cells].map((cell) => {
                const range = document.createRange();
                range.selectNodeContents(cell.firstChild);
                return range.getBoundingClientRect().top;
            })
            """);
        tops.Should().HaveCount(5);
        (tops.Max() - tops.Min()).Should().BeLessThan(1.5, "a name and its values share a line");

        // The menu of an exercise in a workout.
        await phone.StartSessionAsync(await phone.CreateTemplateAsync(app, "Push A", "Bench press"));
        var name = await Phone.BoxAsync(phone.Page.Locator(".ex-card .ex-name").First);
        var menu = await Phone.BoxAsync(phone.Page.Locator(".ex-card .ex-head [data-menu-trigger]").First);
        menu.Height.Should().BeGreaterThanOrEqualTo(44);
        (menu.Y + menu.Height / 2).Should().BeApproximately(name.Y + name.Height / 2, 1, "the menu is level with the name");
    }

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task A_search_in_a_sheet_shows_its_field_and_starts_its_status_with_the_results(string browser)
    {
        await using var phone = await app.SignedInPhoneAsync(browser);
        await phone.GoAsync($"/food/add?date={Workouts.Today}&meal=Lunch");
        await phone.Page.FillAsync("#text", "150 g cooked rice");
        await phone.NavigateByAsync(() => phone.TapAsync("form[action='/food/parse'] button[type=submit]"));
        await phone.TapAsync("[data-change-food]");
        await phone.Page.Locator("#change-food-results .row").First.WaitForAsync();
        await phone.AnimationsDoneAsync("#change-food-sheet .sheet-panel");

        // Dark is the default. Its card shadow was "none", which made the field's border and focus ring invalid with it.
        await phone.Page.Locator("#change-food-sheet input[type=search]").FocusAsync();
        (await phone.Page.EvaluateAsync<string>("() => getComputedStyle(document.querySelector('#change-food-sheet input[type=search]')).boxShadow")).Should().Contain("inset", "the field in use has a ring");

        var starts = await phone.Page.EvaluateAsync<double[]>("""
            () => {
                const status = document.getElementById("change-food-loading");
                status.classList.add("htmx-request");
                return [status.querySelector("i"), document.querySelector("#change-food-results .row-title")].map((e) => e.getBoundingClientRect().left);
            }
            """);
        starts[0].Should().BeApproximately(starts[1], 1, "the status starts where the results do");
        phone.ShouldHaveNoErrors();
    }
}
