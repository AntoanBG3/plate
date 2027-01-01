using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Plate.Core.Domain;
using Plate.Core.Time;

namespace Plate.E2E.Tests;

public class EntryActionFlowTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    [Theory]
    [InlineData(E2EFixture.Chromium, 320, true)]
    [InlineData(E2EFixture.WebKit, 390, false)]
    public async Task Select_three_entries_and_move_to_yesterdays_dinner(string browser, int width, bool bulgarian)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, width: width);
        await phone.WithTargetsAsync(app, bulgarian: bulgarian);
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
