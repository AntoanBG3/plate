using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Plate.Core.Domain;

namespace Plate.E2E.Tests;

/// <summary>Rating sets by the reps left in reserve (SPEC 7).</summary>
public class EffortScaleFlowTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    [Theory]
    [MemberData(nameof(PhoneLayouts.Cases), MemberType = typeof(PhoneLayouts))]
    public async Task A_set_is_rated_by_the_reps_left_and_keeps_its_rating_after_an_edit(string browser, int width, bool bulgarian, Theme theme)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, width: width);
        await phone.SetLayoutAsync(app, bulgarian, theme);
        await phone.SeedWorkoutsAsync(app, "Squat", 2, rpe: 8);
        var page = phone.Page;
        await phone.GoAsync("/settings/training");
        var scale = page.Locator(".effort-scale");
        (await scale.IsVisibleAsync()).Should().BeFalse("there is nothing to choose while rating is off");
        await page.Locator("input[name=trackRpe]").CheckAsync();
        await scale.Locator(".segment:has(input[value=Rir])").TapAsync();
        await page.Locator("form.is-saved").WaitForAsync();
        await phone.GoAsync("/settings/training");
        (await scale.Locator("input[value=Rir]").IsCheckedAsync()).Should().BeTrue();

        await phone.StartSessionAsync(await phone.CreateTemplateAsync(app, "Legs", "Squat"));
        var card = page.Locator(".session-card").First;
        var rows = card.Locator(".rows.working .set-row");
        (await card.Locator("[data-last-time]").InnerTextAsync()).Should().Contain($"×\u00a05\u00a0(2\u00a0{(bulgarian ? "в\u00a0запас" : "left")})");
        (await card.Locator(".set-head .set-rpe").InnerTextAsync()).Should().Be(bulgarian ? "запас" : "left");
        (await rows.First.Locator("select[name=rpe] option").AllInnerTextsAsync()).Should().Equal("–", "0", "0.5", "1", "1.5", "2", "2.5", "3", "3.5", "4", "4.5", "5");

        await rows.First.Locator("select[name=rpe]").SelectOptionAsync(new Microsoft.Playwright.SelectOptionValue { Label = "1.5" });
        await phone.LogSetAsync(rows.First, "80", "8");
        var done = card.Locator(".rows.working .set-row.done").First;
        await done.Locator("input[name=reps]").FillAsync("9");
        await done.Locator("input[name=reps]").BlurAsync();
        await card.Locator(".set-row.done.is-saved").WaitForAsync();
        await page.ReloadAsync();
        (await done.Locator("select[name=rpe] option:checked").InnerTextAsync()).Should().Be("1.5");

        await using var db = app.Db.CreateContext(await app.UserIdAsync(phone));
        var set = await db.Sets.OrderByDescending(x => x.Id).FirstAsync();
        (set.Reps, set.Rpe).Should().Be((9, 8.5m), "ratings are stored as RPE");
        (await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth")).Should().BeTrue();
    }
}
