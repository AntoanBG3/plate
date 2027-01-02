using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Plate.Core.Domain;

namespace Plate.E2E.Tests;

/// <summary>Warming up with one tap (SPEC 5.16, 7).</summary>
public class WarmupRampFlowTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    [Theory]
    [MemberData(nameof(PhoneLayouts.Cases), MemberType = typeof(PhoneLayouts))]
    public async Task One_tap_adds_the_sets_and_they_log_as_suggested_with_or_without_a_connection(string browser, int width, bool bulgarian, Theme theme)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, width: width);
        await phone.SetLayoutAsync(app, bulgarian, theme);
        await phone.SeedWorkoutsAsync(app, "Squat", 1); // 80 kg
        await phone.StartSessionAsync(await phone.CreateTemplateAsync(app, "Legs", "Squat"));
        var page = phone.Page;
        var warmups = page.Locator(".rows.warmups .set-row");
        async Task<IReadOnlyList<string?>> SuggestedAsync() =>
            await page.EvaluateAsync<string[]>("[...document.querySelectorAll('.rows.warmups [data-log-set]:not(.pending)')].map(r => [...r.querySelectorAll('[data-suggested]')].map(i => i.placeholder).join(' × '))");

        await page.Locator("[data-add-slot=warmup]").TapAsync();
        await warmups.Nth(3).WaitForAsync();
        (await SuggestedAsync()).Should().Equal("20 × 10", "30 × 5", "47.5 × 3", "62.5 × 2");
        (await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth")).Should().BeTrue();

        await warmups.First.Locator(".done-btn").TapAsync();
        await page.Locator(".rows.warmups .set-row.done").First.WaitForAsync();
        await phone.Context.SetOfflineAsync(true);
        await warmups.Nth(1).Locator(".done-btn").TapAsync();
        await page.Locator(".rows.warmups .set-row.pending").WaitForAsync();
        await phone.Context.SetOfflineAsync(false);
        await page.WaitForFunctionAsync("document.querySelectorAll('.rows.warmups .set-row.done').length === 2");
        await page.ReloadAsync();
        (await SuggestedAsync()).Should().Equal("47.5 × 3", "62.5 × 2");

        // One the user doesn't want is swiped away and stays away.
        await phone.SwipeLeftAsync(warmups.Nth(2).Locator(".set-n"), 200);
        await warmups.Nth(2).Locator(".set-delete").TapAsync();
        await page.WaitForFunctionAsync("document.querySelectorAll('.rows.warmups .set-row').length === 3");
        await page.ReloadAsync();
        (await SuggestedAsync()).Should().Equal("62.5 × 2");

        await using var db = app.Db.CreateContext(await app.UserIdAsync(phone));
        (await db.Sets.Where(x => x.IsWarmup).OrderBy(x => x.SetNumber).Select(x => $"{x.WeightKg:0.#} × {x.Reps}").ToListAsync()).Should().Equal("20 × 10", "30 × 5");
        (await page.Locator(".rows.working .set-row.done").CountAsync()).Should().Be(0);

        await page.Locator(".ex-actions [data-sheet-open=plates-sheet]").TapAsync();
        await page.Locator(".plates-ramp").Nth(3).WaitForAsync();
    }
}
