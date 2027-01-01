using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace Plate.E2E.Tests;

public class LoadFlowTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    [Theory]
    [InlineData(E2EFixture.Chromium, 320, true)]
    [InlineData(E2EFixture.WebKit, 320, false)]
    [InlineData(E2EFixture.Chromium, 390, false)]
    [InlineData(E2EFixture.WebKit, 390, true)]
    public async Task Both_sides_survive_offline_logging(string browser, int width, bool bulgarian)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, width: width);
        await phone.WithTargetsAsync(app, bulgarian: bulgarian);
        var page = phone.Page;
        await phone.GoAsync("/settings/training");
        await page.Locator("input[name=trackRpe]").CheckAsync();
        await page.Locator("form.is-saved").WaitForAsync();
        var template = await phone.CreateTemplateAsync(app, "Both sides", "Bulgarian split squat", "Assisted pull-up");
        await phone.StartSessionAsync(template);
        var row = page.Locator(".rows.working .set-row").First;
        foreach (var field in new[] { "input[name=weightKg]", "input[name=reps]", "input[name=repsRight]", "select[name=rpe]", ".done-btn" })
        {
            var box = await Phone.BoxAsync(row.Locator(field));
            box.Width.Should().BeGreaterThanOrEqualTo(40, field);
            (box.X + box.Width).Should().BeLessThanOrEqualTo(width);
        }
        phone.ShouldHaveNoErrors();
        await page.Context.SetOfflineAsync(true);
        await row.Locator("input[name=weightKg]").FillAsync("12");
        await row.Locator("input[name=reps]").FillAsync("10");
        (await row.Locator("input[name=repsRight]").GetAttributeAsync("placeholder")).Should().Be("10");
        await row.Locator("input[name=repsRight]").FillAsync("8");
        await row.Locator("select[name=rpe]").SelectOptionAsync("8");
        await row.Locator(".done-btn").TapAsync();
        await page.Locator("#queue-status").WaitForAsync();
        await page.Context.SetOfflineAsync(false);
        await page.EvaluateAsync("() => window.dispatchEvent(new Event('online'))");
        await page.Locator(".set-row.done").First.WaitForAsync();
        // Deliberately going offline produces a network error in the browser console.
        phone.Errors.RemoveAll(e => e is "Failed to load resource: net::ERR_INTERNET_DISCONNECTED"
            or "Failed to load resource: WebKit encountered an internal error");
        await using var db = app.Db.CreateContext(await app.UserIdAsync(phone));
        var set = await db.Sets.SingleAsync();
        (set.Reps, set.RepsRight, set.Rpe).Should().Be((10, 8, 8m));
        await page.Locator("[data-ex-toggle]").Last.TapAsync();
        var assisted = page.Locator(".exercise").Last;
        (await assisted.Locator(".set-head").InnerTextAsync()).Should().Contain(bulgarian ? "Помощ" : "Help");
        await phone.LogSetAsync(assisted.Locator(".rows.working .set-row").First, "25", "10");
        await assisted.Locator(".set-row.done").WaitForAsync();
        (await db.Sets.CountAsync()).Should().Be(2);
        phone.ShouldHaveNoErrors();
    }
}
