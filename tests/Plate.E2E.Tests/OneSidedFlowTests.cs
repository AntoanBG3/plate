using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Plate.Core.Domain;

namespace Plate.E2E.Tests;

/// <summary>Switching an exercise to one arm in the middle of a workout (SPEC 5.2, 7).</summary>
public class OneSidedFlowTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    [Theory]
    [MemberData(nameof(PhoneLayouts.Cases), MemberType = typeof(PhoneLayouts))]
    public async Task The_switch_gives_the_open_workout_left_and_right(string browser, int width, bool bulgarian, Theme theme)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, width: width);
        await phone.SetLayoutAsync(app, bulgarian, theme);
        await phone.StartSessionAsync(await phone.CreateTemplateAsync(app, "Arms", "Lateral raise"));
        var page = phone.Page;
        var card = page.Locator(".session-card").First;
        (await card.Locator("[name=repsRight]").CountAsync()).Should().Be(0);

        await card.Locator(".menu-wrap [data-menu-trigger]").TapAsync();
        await card.Locator("[role=menuitem][hx-get*='/settings']").TapAsync();
        var sheet = page.Locator("#exercise-sheet");
        var toggle = sheet.Locator("#one-sided");
        await toggle.WaitForAsync();
        await phone.AnimationsDoneAsync("#exercise-sheet .sheet-panel");
        var count = sheet.Locator("[data-dumbbell-load]");
        (await count.IsVisibleAsync()).Should().BeTrue();
        await toggle.TapAsync();
        (await count.IsVisibleAsync()).Should().BeFalse("one arm holds one dumbbell");
        (await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth")).Should().BeTrue();
        await phone.NavigateByAsync(() => sheet.Locator("button[type=submit]").TapAsync());

        var row = page.Locator(".session-card").First.Locator(".rows.working .set-row").First;
        await row.Locator("[name=weightKg]").FillAsync("6");
        await row.Locator("[name=reps]").FillAsync("12");
        await row.Locator("[name=repsRight]").FillAsync("11");
        await row.Locator(".done-btn").TapAsync();
        await page.Locator(".rows.working .set-row.done").WaitForAsync();
        await using var db = app.Db.CreateContext(await app.UserIdAsync(phone));
        var set = await db.Sets.Include(x => x.SessionExercise).SingleAsync();
        (set.Reps, set.RepsRight, set.SessionExercise.IsUnilateral, set.SessionExercise.DumbbellLoad).Should().Be((12, 11, true, DumbbellLoad.Total));
    }
}
