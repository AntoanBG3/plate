using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace Plate.E2E.Tests;

public class FoodDayFlowTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    [Theory]
    [InlineData(E2EFixture.Chromium, 320, true)]
    [InlineData(E2EFixture.WebKit, 390, false)]
    public async Task A_day_note_and_incomplete_mark_survive_reopening_the_day(string browser, int width, bool bulgarian)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, width: width);
        await phone.WithTargetsAsync(app, bulgarian: bulgarian);
        var page = phone.Page;
        await phone.GoAsync("/food");
        await page.Locator(".fd-steps a").First.TapAsync();
        await page.Locator(".fd-to-today").WaitForAsync();
        await page.Locator("input[name=note]").FillAsync("Lunch out");
        await page.Locator("input[name=incomplete]").CheckAsync();
        await page.Locator("form.is-saved").WaitForAsync();
        await phone.GoAsync(page.Url);
        (await page.Locator("[data-day-note]").InnerTextAsync()).Should().Be("Lunch out");
        (await page.Locator("input[name=incomplete]").IsCheckedAsync()).Should().BeTrue();
        (await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth")).Should().BeTrue();
        await phone.GoAsync("/settings/features");
        await page.Locator("#feature-DayNotes").UncheckAsync();
        await page.Locator("form.is-saved").WaitForAsync();
        await phone.GoAsync("/food");
        (await page.Locator("input[name=incomplete]").CountAsync()).Should().Be(0);
        await using var db = app.Db.CreateContext(await app.UserIdAsync(phone));
        (await db.FoodDays.SingleAsync()).Note.Should().Be("Lunch out");
        phone.ShouldHaveNoErrors();
    }
}
