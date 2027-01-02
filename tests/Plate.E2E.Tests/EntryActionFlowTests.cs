using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Plate.Core.Domain;
using Plate.Core.Time;

namespace Plate.E2E.Tests;

public class EntryActionFlowTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    [Fact]
    public async Task Back_after_selection_delete_leaves_the_food_diary()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        await phone.WithTargetsAsync(app, false);
        var page = phone.Page;
        var id = await app.UserIdAsync(phone);
        await using var db = app.Db.CreateContext(id);
        var day = UserClock.Today(DateTimeOffset.UtcNow, UserProfile.DefaultTimeZoneId);
        db.FoodLog.Add(new FoodLogEntry { UserId = id, Date = day, Meal = Meal.Lunch, Description = "Lunch", Grams = 100, Kcal = 200, CreatedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        await phone.GoAsync("/train");
        await phone.GoAsync("/food");
        await page.Locator("[data-select-entries]").TapAsync();
        await page.ReloadAsync();
        await page.Locator(".food-day.selecting").WaitForAsync();
        await page.Locator(".entry-check").TapAsync();
        await page.Locator("[data-batch-delete] button").TapAsync();
        await page.Locator(".food-day:not(.selecting)").WaitForAsync();
        await page.EvaluateAsync("history.back()");
        await page.WaitForURLAsync("**/train", new() { Timeout = 5000 });
        phone.ShouldHaveNoErrors();
    }

    [Theory]
    [MemberData(nameof(PhoneLayouts.Cases), MemberType = typeof(PhoneLayouts))]
    public async Task Select_three_entries_and_move_to_yesterdays_dinner(string browser, int width, bool bulgarian, Theme theme)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, width: width);
        await phone.SetLayoutAsync(app, bulgarian, theme);
        var page = phone.Page;
        var id = await app.UserIdAsync(phone);
        await using var db = app.Db.CreateContext(id);
        var day = UserClock.Today(DateTimeOffset.UtcNow, UserProfile.DefaultTimeZoneId);
        foreach (var name in new[] { "Lunch", "Bread", "Fruit" })
            db.FoodLog.Add(new FoodLogEntry { UserId = id, Date = day, Meal = Meal.Lunch, Description = name, Grams = 100, Kcal = 200, CreatedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        await phone.GoAsync("/food");
        const string Middle = "e => { const r = e.getBoundingClientRect(); return r.top + r.height / 2; }";
        (await page.Locator(".fd-step").First.EvaluateAsync<double>(Middle)).Should().BeApproximately(
            await page.Locator("h1").EvaluateAsync<double>(Middle), 1, "the arrows are level with the day's name");
        const string Clear = "() => getComputedStyle(document.querySelector('.topbar')).backgroundColor === 'rgba(0, 0, 0, 0)'";
        (await page.EvaluateAsync<bool>(Clear)).Should().BeTrue("nothing is under the bar yet");
        // The date and the arrows are under the bar now, and the day's name still shows.
        await page.EvaluateAsync("window.scrollTo(0, 45)");
        await page.WaitForFunctionAsync("() => document.querySelector('.topbar.is-covering:not(.is-compact)')");
        await phone.AnimationsDoneAsync(".topbar");
        (await page.EvaluateAsync<bool>(Clear)).Should().BeFalse("Select isn't drawn over the arrows");
        await page.EvaluateAsync("window.scrollTo(0, 0)");
        await page.WaitForFunctionAsync("() => !document.querySelector('.topbar.is-covering')");
        await page.EvaluateAsync("window.scrollTo(0, document.documentElement.scrollHeight)");
        await page.WaitForFunctionAsync("() => document.querySelector('.topbar.is-compact')");
        var select = page.Locator("[data-select-entries]");
        (await select.EvaluateAsync<bool>("e => { const r = e.getBoundingClientRect(); return r.width >= 44 && r.height >= 44 && e.contains(document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2)); }"))
            .Should().BeTrue("Select stays in reach however far the page is scrolled");
        const string Right = "e => e.getBoundingClientRect().right";
        var kcal = page.Locator("#meal-lunch .fd-entry-kcal").First;
        var (rowKcal, mealKcal) = (await kcal.EvaluateAsync<double>(Right), await page.Locator("#meal-lunch .fd-meal-kcal").EvaluateAsync<double>(Right));
        await select.TapAsync();
        await page.Locator(".food-day.selecting").WaitForAsync();
        (await kcal.EvaluateAsync<double>(Right)).Should().BeApproximately(rowKcal, 0.5, "the checks take the chevrons' place");
        (await page.Locator("#meal-lunch .fd-meal-kcal").EvaluateAsync<double>(Right)).Should().BeApproximately(mealKcal, 0.5);
        await page.EvaluateAsync("history.back()");
        await page.Locator(".food-day:not(.selecting)").WaitForAsync();
        await page.Locator("[data-select-entries]").TapAsync();
        foreach (var check in await page.Locator(".entry-check").AllAsync()) await check.TapAsync();
        (await page.Locator("[data-selection-count]").InnerTextAsync()).Should().Be("3");
        (await page.Locator("[data-selection-kcal]").InnerTextAsync()).Should().Be("600");
        (await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth")).Should().BeTrue();
        (await page.EvaluateAsync<bool>("() => { const colour = s => getComputedStyle(document.querySelector(s)).backgroundColor; return colour('.entry-bar') !== colour('.fd-card') && !colour('.entry-bar').includes('rgba'); }"))
            .Should().BeTrue("the bar stands out from the cards it floats over");
        await page.Locator("[data-batch=move]").TapAsync();
        (await page.Locator("[data-move-names]").InnerTextAsync()).Should().Be("Lunch, Bread, Fruit");
        (await page.Locator("[data-move-option][value=Lunch]").IsVisibleAsync()).Should().BeFalse("they are in that meal already");
        await page.Locator("[data-day-choice]").Last.TapAsync();
        (await page.Locator("[data-move-option][value=Lunch]").IsVisibleAsync()).Should().BeTrue("yesterday's lunch is another place");
        await page.Locator("[data-move-option][value=Dinner]").TapAsync();
        await page.Locator(".fd-to-today").WaitForAsync();
        (await page.Locator("#meal-dinner .fd-entry").CountAsync()).Should().Be(3);
        (await db.FoodLog.CountAsync(e => e.Meal == Meal.Dinner && e.Date == day.AddDays(-1))).Should().Be(3);
        await page.Locator("#toast:not([hidden]) .toast-action button").TapAsync();
        await page.Locator(".food-day[data-today] #meal-lunch .fd-entry").Nth(2).WaitForAsync();
        (await db.FoodLog.CountAsync(e => e.Meal == Meal.Lunch && e.Date == day)).Should().Be(3);
        phone.ShouldHaveNoErrors();
    }
}
