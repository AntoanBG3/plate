using Plate.Core.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace Plate.E2E.Tests;

public class LoadFlowTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    [Theory]
    [MemberData(nameof(PhoneLayouts.Cases), MemberType = typeof(PhoneLayouts))]
    public async Task Both_sides_survive_offline_logging(string browser, int width, bool bulgarian, Theme theme)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, width: width);
        await phone.SetLayoutAsync(app, bulgarian, theme);
        var page = phone.Page;
        await phone.GoAsync("/settings/training");
        await page.Locator("input[name=trackRpe]").CheckAsync();
        await page.Locator("form.is-saved").WaitForAsync();
        var template = await phone.CreateTemplateAsync(app, "Both sides", "Bulgarian split squat", "Assisted pull-up",
            "Pull-up", "Assisted dip", "Dumbbell bench press");
        var session = await phone.StartSessionAsync(template);
        var row = page.Locator(".rows.working .set-row").First;
        foreach (var field in new[] { "input[name=weightKg]", "input[name=reps]", "input[name=repsRight]", "select[name=rpe]", ".done-btn" })
        {
            var box = await Phone.BoxAsync(row.Locator(field));
            box.Width.Should().BeGreaterThanOrEqualTo(40, field);
            (box.X + box.Width).Should().BeLessThanOrEqualTo(width);
        }
        var heads = page.Locator(".exercise").First.Locator(".set-head > span");
        foreach (var (index, text) in new[] { (3, bulgarian ? "ляво" : "Left"), (4, bulgarian ? "дясно" : "Right") })
        {
            (await heads.Nth(index).InnerTextAsync()).Should().Be(text);
            (await heads.Nth(index).EvaluateAsync<bool>("h => h.scrollWidth <= h.clientWidth")).Should().BeTrue("the word fits its column");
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
        var second = page.Locator(".rows.working .set-row").Nth(1);
        (await second.Locator("input[name=repsRight]").GetAttributeAsync("placeholder")).Should().Be("8");
        (await page.Locator(".ex-fold [data-ex-summary]").First.TextContentAsync()).Should().Contain("10/8");
        await page.Context.SetOfflineAsync(false);
        await page.EvaluateAsync("() => window.dispatchEvent(new Event('online'))");
        await page.Locator(".set-row.done").First.WaitForAsync();
        // Deliberately going offline produces a network error in the browser console.
        phone.Errors.RemoveAll(e => e is "Failed to load resource: net::ERR_INTERNET_DISCONNECTED"
            or "Failed to load resource: WebKit encountered an internal error");
        await using var db = app.Db.CreateContext(await app.UserIdAsync(phone));
        var set = await db.Sets.SingleAsync();
        (set.Reps, set.RepsRight, set.Rpe).Should().Be((10, 8, 8m));
        await second.Locator(".done-btn").TapAsync();
        await page.Locator(".set-row.done").Nth(1).WaitForAsync();
        (await db.Sets.CountAsync(s => s.Reps == 10 && s.RepsRight == 8)).Should().Be(2);
        await page.Locator("[data-ex-toggle]").Nth(1).TapAsync();
        var assisted = page.Locator(".exercise").Nth(1);
        (await assisted.Locator(".set-head").InnerTextAsync()).Should().Contain(bulgarian ? "Помощ" : "Help");
        await phone.LogSetAsync(assisted.Locator(".rows.working .set-row").First, "25", "10");
        await assisted.Locator(".set-row.done").WaitForAsync();
        foreach (var (index, kg) in new[] { (2, "0"), (3, "20"), (4, "16") })
        {
            var exercise = page.Locator(".exercise").Nth(index);
            await exercise.Locator("[data-ex-toggle]").TapAsync();
            await phone.LogSetAsync(exercise.Locator(".rows.working .set-row").First, kg, "6");
            await exercise.Locator(".set-row.done").WaitForAsync();
        }
        (await db.Sets.CountAsync()).Should().Be(6);
        (await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth")).Should().BeTrue();
        await phone.PostAsync($"/train/sessions/{session}/finish");
        var pullUp = await app.ExerciseIdAsync("Pull-up");
        await phone.GoAsync($"/progress?exerciseId={pullUp}");
        (await page.Locator("form:has(#exerciseId) + .chart-card .chart-value").InnerTextAsync()).Should().Contain("96");
        phone.ShouldHaveNoErrors();
    }
}
