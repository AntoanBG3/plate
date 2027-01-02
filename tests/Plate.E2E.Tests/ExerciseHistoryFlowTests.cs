using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Plate.Core.Domain;

namespace Plate.E2E.Tests;

/// <summary>An exercise's history over a running workout, which stays as it was (SPEC 7).</summary>
public class ExerciseHistoryFlowTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    [Theory]
    [MemberData(nameof(PhoneLayouts.Cases), MemberType = typeof(PhoneLayouts))]
    public async Task The_sheet_opens_from_the_name_and_leaves_what_was_typed_and_the_rest_timer(string browser, int width, bool bulgarian, Theme theme)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, width: width);
        await phone.SetLayoutAsync(app, bulgarian, theme);
        await phone.SeedWorkoutsAsync(app, "Squat", 12);
        await phone.StartSessionAsync(await phone.CreateTemplateAsync(app, "Legs", "Squat", "Leg press"));
        var page = phone.Page;
        var rows = page.Locator(".session-card").First.Locator(".rows.working .set-row");
        await phone.LogSetAsync(rows.First, "100", "5");
        await page.Locator("#rest-timer:not([hidden])").WaitForAsync();
        await rows.Nth(1).Locator("input[name=weightKg]").FillAsync("101.5");

        var name = page.Locator(".ex-name-btn").First;
        (await name.EvaluateAsync<bool>("e => { const r = e.getBoundingClientRect(); return [-10, r.height + 10].every(dy => document.elementFromPoint(r.left + 10, r.top + dy) === e); }"))
            .Should().BeTrue("the name is as tall to tap as any button");
        await name.TapAsync();
        var sheet = page.Locator("#exercise-sheet");
        await sheet.Locator(".ex-history-row").First.WaitForAsync();
        await phone.AnimationsDoneAsync("#exercise-sheet .sheet-panel");

        (await sheet.Locator(".ex-history-row").CountAsync()).Should().Be(8);
        (await sheet.Locator(".ex-history-row .num").First.InnerTextAsync()).Should().StartWith("91\u00a0×\u00a05", "the running workout isn't history yet");
        (await sheet.Locator("svg.spark circle").CountAsync()).Should().Be(10);
        (await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth")).Should().BeTrue();
        await sheet.Locator("[data-sheet-close]").TapAsync();
        await sheet.WaitForAsync(new() { State = Microsoft.Playwright.WaitForSelectorState.Hidden });
        (await rows.Nth(1).Locator("input[name=weightKg]").InputValueAsync()).Should().Be("101.5");
        (await page.Locator("#rest-timer").IsVisibleAsync()).Should().BeTrue();

        await phone.Context.SetOfflineAsync(true);
        await name.TapAsync();
        await sheet.Locator("[data-sheet-load-status]", new() { HasText = bulgarian ? "Страницата не се зареди" : "Couldn't load the page" }).WaitForAsync();
        await phone.Context.SetOfflineAsync(false);
    }
}
