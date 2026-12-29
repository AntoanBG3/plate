using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace Plate.E2E.Tests;

/// <summary>Timed sets and the RPE column on a phone (SPEC 7).</summary>
public class TimedSetFlowTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task A_plank_is_timed_rated_and_saved_at_320_px(string browser)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, width: 320);
        await phone.WithTargetsAsync(app, bulgarian: true);
        await phone.GoAsync("/settings/training");
        await phone.Page.Locator("input[name=trackRpe]").CheckAsync();
        await phone.Page.Locator("form.is-saved").WaitForAsync();
        var template = await phone.CreateTemplateAsync(app, "Core", "Plank", "Bench press");
        await phone.StartSessionAsync(template);
        var page = phone.Page;
        var rows = page.Locator(".exercise").First.Locator(".rows.working .set-row");

        foreach (var field in new[] { "input[name=weightKg]", "input[name=reps]", "select[name=rpe]", ".done-btn" })
        {
            var box = await Phone.BoxAsync(rows.First.Locator(field));
            box.Width.Should().BeGreaterThanOrEqualTo(40, "{0} has to be readable and tappable", field);
            (box.X + box.Width).Should().BeLessThanOrEqualTo(320);
        }

        // The timer counts into the first row; the ✓ stops it and logs what it counted.
        var timer = page.Locator("[data-hold-timer]");
        var start = await Phone.BoxAsync(timer);
        await timer.TapAsync();
        await page.Locator(".is-holding").WaitForAsync();
        var stop = await Phone.BoxAsync(timer);
        (stop.X, stop.Y, stop.Width).Should().Be((start.X, start.Y, start.Width), "Stop stays under the finger");
        await page.WaitForFunctionAsync("() => Number(document.querySelector('.rows.working input[name=reps]').value) >= 2");
        await rows.First.Locator("select[name=rpe]").SelectOptionAsync("8.5");
        await rows.First.Locator(".done-btn").TapAsync();
        await page.Locator(".set-row.done").WaitForAsync();
        (await page.Locator(".is-holding").CountAsync()).Should().Be(0);
        (await rows.First.Locator("select[name=rpe]").InputValueAsync()).Should().Be("8.5");
        (await rows.Nth(1).Locator("input[name=reps]").GetAttributeAsync("placeholder")).Should().MatchRegex("^[2-9]$", "the next hold starts from this one");

        // A second tap on the timer stops it without logging, and what it counted survives a reload with its rating.
        await page.Locator("[data-hold-timer]").TapAsync();
        await page.Locator("[data-hold-timer].is-holding").TapAsync();
        await rows.Nth(1).Locator("select[name=rpe]").SelectOptionAsync("7");
        await phone.GoAsync(page.Url);
        (await rows.Nth(1).Locator("input[name=reps]").InputValueAsync()).Should().NotBeEmpty();
        (await rows.Nth(1).Locator("select[name=rpe]").InputValueAsync()).Should().Be("7");
        (await page.Locator(".set-row.done").CountAsync()).Should().Be(1);

        await using var db = app.Db.CreateContext(await app.UserIdAsync(phone));
        var set = await db.Sets.SingleAsync();
        set.Reps.Should().Be(0);
        set.Rpe.Should().Be(8.5m);
        set.Seconds.Should().BeInRange(2, 20);
        phone.ShouldHaveNoErrors();
    }
}
