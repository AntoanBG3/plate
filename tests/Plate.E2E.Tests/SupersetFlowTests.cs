using FluentAssertions;
using Microsoft.Playwright;

namespace Plate.E2E.Tests;

/// <summary>Supersets end-to-end on a 390 px phone: linking, combined card, alternating next set, and end-of-round rest (SPEC 7).</summary>
public class SupersetFlowTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task Linking_a_superset_alternates_sets_skips_mid_round_rest_and_folds_when_done(string browser)
    {
        await using var phone = await app.SignedInPhoneAsync(browser);
        var template = await phone.CreateTemplateAsync(app, "Arms", "Barbell curl", "Triceps pushdown", "Bench press");
        await phone.GoAsync($"/train/templates/{template}");

        // Set 2 sets on each exercise so the full superset finishes quickly.
        for (var i = 0; i < 3; i++)
        {
            var card = phone.Page.Locator(".exercise").Nth(i);
            await card.Locator("input[name=workingSets]").FillAsync("2");
            await phone.Page.Locator(".large-title").TapAsync();
            await card.Locator("form.is-saved").WaitForAsync(new() { Timeout = 5_000 });
        }

        // Link Barbell curl with Tricep pushdown from the template menu.
        var firstCard = phone.Page.Locator(".exercise").First;
        await firstCard.Locator("[data-menu-trigger]").TapAsync();
        await phone.NavigateByAsync(() => firstCard.GetByRole(AriaRole.Menuitem, new() { Name = "Superset with next" }).TapAsync());
        await phone.Page.Locator(".superset-group").WaitForAsync();
        (await phone.Page.Locator(".superset-group .ss-letter").AllTextContentsAsync()).Should().Equal("A", "B");

        // Start the session: one combined superset card is open and Bench press is folded below it.
        await phone.StartSessionAsync(template);
        var superset = phone.Page.Locator(".superset-card");
        await superset.WaitForAsync();
        (await superset.GetAttributeAsync("class")).Should().NotContain("is-folded");
        (await phone.Page.Locator(".ex-card:not(.superset-card)").First.GetAttributeAsync("class")).Should().Contain("is-folded");

        var exA = superset.Locator(".exercise").Nth(0);
        var exB = superset.Locator(".exercise").Nth(1);
        var rowsA = exA.Locator(".rows.working .set-row");
        var rowsB = exB.Locator(".rows.working .set-row");

        // Initially A1 is next.
        (await rowsA.Nth(0).GetAttributeAsync("class")).Should().Contain("is-next");

        // Log A1: B1 becomes next, combined card stays open, and rest timer stays hidden mid-round.
        await phone.LogSetAsync(rowsA.Nth(0), "30", "10");
        await rowsA.Nth(0).And(phone.Page.Locator(".set-row.done")).WaitForAsync();
        (await rowsB.Nth(0).GetAttributeAsync("class")).Should().Contain("is-next");
        (await superset.GetAttributeAsync("class")).Should().NotContain("is-folded");
        (await phone.Page.Locator("#rest-timer").IsHiddenAsync()).Should().BeTrue("no rest timer mid-round between A and B");

        // Log B1: end of round 1 -> rest timer starts and A2 becomes next.
        await phone.LogSetAsync(rowsB.Nth(0), "25", "12");
        await rowsB.Nth(0).And(phone.Page.Locator(".set-row.done")).WaitForAsync();
        await phone.Page.Locator("#rest-timer:not([hidden])").WaitForAsync();
        (await rowsA.Nth(1).GetAttributeAsync("class")).Should().Contain("is-next");
        (await phone.Page.Locator("[data-rest-next-short]").TextContentAsync()).Should().Contain("Barbell curl");

        // Log A2 (mid-round 2: timer clears, B2 is next), then B2 (superset done -> folds and opens Bench press).
        await phone.LogSetAsync(rowsA.Nth(1), "30", "10");
        await rowsA.Nth(1).And(phone.Page.Locator(".set-row.done")).WaitForAsync();
        (await phone.Page.Locator("#rest-timer").IsHiddenAsync()).Should().BeTrue();
        (await rowsB.Nth(1).GetAttributeAsync("class")).Should().Contain("is-next");

        await phone.LogSetAsync(rowsB.Nth(1), "25", "12");
        await rowsB.Nth(1).And(phone.Page.Locator(".set-row.done")).WaitForAsync();
        await phone.Page.Locator(".superset-card.is-folded").WaitForAsync(new() { Timeout = 5_000 });
        (await phone.Page.Locator(".ex-card:not(.superset-card)").First.GetAttributeAsync("class")).Should().NotContain("is-folded");

        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task Removing_from_superset_in_an_active_session_splits_back_to_separate_cards()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        var template = await phone.CreateTemplateAsync(app, "Split", "Barbell curl", "Triceps pushdown");
        await phone.StartSessionAsync(template);

        var first = phone.Page.Locator(".exercise").First;
        await first.Locator("[data-menu-trigger]").TapAsync();
        await phone.NavigateByAsync(() => first.GetByRole(AriaRole.Menuitem, new() { Name = "Superset with next" }).TapAsync());
        await phone.Page.Locator(".superset-card").WaitForAsync();

        var memberA = phone.Page.Locator(".superset-card .exercise").First;
        await memberA.Locator("[data-menu-trigger]").TapAsync();
        await phone.NavigateByAsync(() => memberA.GetByRole(AriaRole.Menuitem, new() { Name = "Remove from superset" }).TapAsync());
        (await phone.Page.Locator(".superset-card").CountAsync()).Should().Be(0);
        (await phone.Page.Locator(".ex-card").CountAsync()).Should().Be(2);

        phone.ShouldHaveNoErrors();
    }
}
