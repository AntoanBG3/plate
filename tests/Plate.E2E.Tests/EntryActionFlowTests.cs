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
        await page.Locator("[data-select-entries]").TapAsync();
        await page.EvaluateAsync("history.back()");
        await page.Locator(".food-day:not(.selecting)").WaitForAsync();
        await page.Locator("[data-select-entries]").TapAsync();
        foreach (var check in await page.Locator(".entry-check").AllAsync()) await check.TapAsync();
        (await page.Locator("[data-selection-count]").InnerTextAsync()).Should().Be("3");
        (await page.Locator("[data-selection-kcal]").InnerTextAsync()).Should().Be("600");
        (await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth")).Should().BeTrue();
        await page.Locator("[data-batch=move]").TapAsync();
        await page.Locator("[data-batch-date] button").Last.TapAsync();
        await page.Locator("[data-move-option][value=Dinner]").TapAsync();
        await page.Locator(".fd-to-today").WaitForAsync();
        (await page.Locator("#meal-dinner .fd-entry").CountAsync()).Should().Be(3);
        (await db.FoodLog.CountAsync(e => e.Meal == Meal.Dinner && e.Date == day.AddDays(-1))).Should().Be(3);
        phone.ShouldHaveNoErrors();
    }
}
