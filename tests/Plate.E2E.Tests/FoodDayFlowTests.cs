using Plate.Core.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace Plate.E2E.Tests;

public class FoodDayFlowTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    [Theory]
    [MemberData(nameof(PhoneLayouts.Cases), MemberType = typeof(PhoneLayouts))]
    public async Task A_day_note_and_incomplete_mark_survive_reopening_the_day(string browser, int width, bool bulgarian, Theme theme)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, width: width);
        await phone.SetLayoutAsync(app, bulgarian, theme);
        var page = phone.Page;
        var id = await app.UserIdAsync(phone);
        await using var db = app.Db.CreateContext(id);
        var yesterday = Plate.Core.Time.UserClock.Today(DateTimeOffset.UtcNow, UserProfile.DefaultTimeZoneId).AddDays(-1);
        db.Bodyweights.Add(new() { UserId = id, Date = yesterday, WeightKg = 80 });
        db.FoodLog.Add(new() { UserId = id, Date = yesterday, Meal = Meal.Lunch, Description = "Lunch", Grams = 100, Kcal = 600, CreatedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        await phone.GoAsync("/today");
        var missing = page.Locator("[data-adaptive-missing]");
        (await missing.InnerTextAsync()).Should().Contain("9");
        await phone.GoAsync("/food");
        await page.Locator(".fd-steps a").First.TapAsync();
        await page.Locator(".fd-to-today").WaitForAsync();
        var gap = await page.EvaluateAsync<double>("document.querySelector('[data-day-form]').getBoundingClientRect().top - document.querySelector('.fd-meals').getBoundingClientRect().bottom");
        gap.Should().BeGreaterThanOrEqualTo(12, "the note is a card of its own, not stuck to the last meal");
        var help = page.Locator("[data-day-form] .info-popover");
        (await help.IsVisibleAsync()).Should().BeFalse("the explanation waits behind the question mark");
        await page.Locator("[data-day-form] .info-btn").TapAsync();
        await page.Locator("[data-day-form] .info-popover.is-open").WaitForAsync();
        (await help.InnerTextAsync()).Should().NotBeEmpty();
        (await page.Locator("#day-counts").IsCheckedAsync()).Should().BeTrue("a day counts until told otherwise, and the question mark is not the switch");
        await page.Keyboard.PressAsync("Escape");
        await page.Locator("textarea[name=note]").FillAsync("Lunch out");
        await page.Locator("textarea[name=note]").PressAsync("Enter");
        await page.Locator("form.is-saved").WaitForAsync();
        (await page.Locator("textarea[name=note]").InputValueAsync()).Should().Be("Lunch out", "Done saves without adding a line");
        await page.Locator("#day-counts").UncheckAsync();
        await page.Locator("form.is-saved").WaitForAsync();
        (await page.Locator("[data-day-note]").TextContentAsync(new() { Timeout = 2000 })).Should().Be("Lunch out");
        await phone.GoAsync(page.Url);
        (await page.Locator("[data-day-note]").InnerTextAsync()).Should().Be("Lunch out");
        (await page.Locator("#day-counts").IsCheckedAsync()).Should().BeFalse();
        Task<bool> LeftOutAsync() => db.FoodDays.AnyAsync(d => d.Date == yesterday && d.Incomplete);
        (await LeftOutAsync()).Should().BeTrue();
        foreach (var counts in new[] { true, false })
        {
            await page.Locator("#day-counts").SetCheckedAsync(counts);
            await page.Locator("form.is-saved").WaitForAsync();
            (await LeftOutAsync()).Should().Be(!counts, "the switch works in both directions");
            await phone.GoAsync(page.Url);
            (await page.Locator("#day-counts").IsCheckedAsync()).Should().Be(counts);
        }
        (await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth")).Should().BeTrue();
        await page.Locator("textarea[name=note]").FillAsync("");
        await page.Locator("textarea[name=note]").BlurAsync();
        await page.Locator("form.is-saved").WaitForAsync();
        (await page.Locator("[data-day-note]").IsVisibleAsync()).Should().BeFalse();
        await page.Locator("textarea[name=note]").FillAsync("Lunch out");
        await page.Locator("textarea[name=note]").BlurAsync();
        await page.Locator("form.is-saved").WaitForAsync();
        await phone.GoAsync("/today");
        (await missing.InnerTextAsync()).Should().Contain("10");
        await phone.GoAsync("/settings/features");
        await page.Locator("#feature-DayNotes").UncheckAsync();
        await page.Locator("form.is-saved").WaitForAsync();
        await phone.GoAsync("/food");
        (await page.Locator("#day-counts").CountAsync()).Should().Be(0);
        (await db.FoodDays.SingleAsync()).Note.Should().Be("Lunch out");
        phone.ShouldHaveNoErrors();
    }
}
