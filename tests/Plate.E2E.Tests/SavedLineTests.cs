using FluentAssertions;
using Microsoft.Playwright;

namespace Plate.E2E.Tests;

/// <summary>Where "Saved" shows after a change that saves itself: with room above and below it for as long as it is shown.</summary>
public class SavedLineTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    /// <summary>The space from the shown "Saved" to the element above it and to the one below, or to the bottom of its own card or row.</summary>
    private static async Task<(double Above, double Below)> GapsAsync(Phone phone, string saved, string above, string? below = null)
    {
        // It used to creep towards the card above while it was shown, so it is measured late in that time. The animation is
        // set there, and in the same step as the line is found, so a slow machine can't miss it.
        var found = await phone.Page.WaitForFunctionAsync("""
            ([saved, above, below]) => {
                const line = document.querySelector(saved);
                if (!line || !line.offsetParent) return null;
                for (const animation of line.parentElement.getAnimations()) {
                    animation.pause();
                    animation.currentTime = 1600;
                }
                const box = (e) => e.getBoundingClientRect();
                const end = below ? box(document.querySelector(below)).top : box(line.closest('form')).bottom;
                return [box(line).top - box(document.querySelector(above)).bottom, end - box(line).bottom];
            }
            """, new[] { saved, above, below });
        var gaps = await found.JsonValueAsync<double[]>();
        return (gaps[0], gaps[1]);
    }

    [Theory]
    [InlineData(E2EFixture.Chromium, false)]
    [InlineData(E2EFixture.WebKit, false)]
    [InlineData(E2EFixture.Chromium, true)]
    public async Task Saved_in_Settings_sits_midway_between_two_cards(string browser, bool reducedMotion)
    {
        await using var phone = await app.SignedInPhoneAsync(browser);
        await phone.WithTargetsAsync(app);
        if (reducedMotion) await phone.Page.EmulateMediaAsync(new() { ReducedMotion = ReducedMotion.Reduce });
        await phone.GoAsync("/settings/goal");
        await phone.Page.FillAsync("#protein", "2");
        await phone.Page.Locator("#protein").BlurAsync();

        var (above, below) = await GapsAsync(phone, "#goal-form.is-saved .autosave-status [data-state=saved]",
            "#goal-form .section:nth-of-type(1) .list", "#goal-form .section:nth-of-type(2) .section-title");

        above.Should().BeGreaterThanOrEqualTo(12);
        Math.Abs(above - below).Should().BeLessThanOrEqualTo(4, $"{above} above and {below} below");
    }

    /// <summary>
    /// A card with a footnote keeps it: the line came between the two and was drawn over the footnote. Where the
    /// card has none of its own, the test adds it.
    /// </summary>
    [Theory]
    [InlineData(E2EFixture.Chromium, "/settings/notifications", "[name=weighInReminder]", 1, true)]
    [InlineData(E2EFixture.WebKit, "/settings/notifications", "[name=weighInReminder]", 1, true)]
    [InlineData(E2EFixture.WebKit, "/settings/notifications", "[name=weighInReminder]", 1, false)]
    [InlineData(E2EFixture.Chromium, "/settings/training", "[name=trackRpe]", 4, false)]
    [InlineData(E2EFixture.Chromium, "/settings/training", "[name=showWorkoutsOnToday]", 1, true)]
    public async Task Saved_sits_midway_between_a_card_or_its_footnote_and_a_title_with_an_explanation(string browser, string path, string field, int section, bool footnote)
    {
        await using var phone = await app.SignedInPhoneAsync(browser);
        await phone.GoAsync(path);
        var form = "form[data-status-near]";
        var card = $"{form} .section:nth-of-type({section})";
        if (footnote)
        {
            await phone.Page.Locator($"{card} .list").EvaluateAsync("""
                card => {
                    if (card.nextElementSibling?.matches(".section-footer")) return;
                    const note = document.createElement("p");
                    note.className = "section-footer";
                    note.textContent = "A footnote under the card.";
                    card.after(note);
                }
                """);
        }

        await phone.TapAsync(field);
        var (above, below) = await GapsAsync(phone, $"{form}.is-saved .autosave-status [data-state=saved]",
            $"{card} {(footnote ? ".section-footer" : ".list")}", $"{form} .section:nth-of-type({section + 1}) .section-title");

        above.Should().BeGreaterThanOrEqualTo(12);
        Math.Abs(above - below).Should().BeLessThanOrEqualTo(4, $"{above} above and {below} below");
    }

    [Fact]
    public async Task Saved_on_a_template_and_a_logged_set_has_room_above_and_below()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        var template = await phone.CreateTemplateAsync(app, "Upper", "Bench press");
        await phone.GoAsync($"/train/templates/{template}");
        await phone.Page.Locator(".exercise input[name=repMax]").FillAsync("14");
        await phone.Page.Locator(".large-title").TapAsync();
        var card = await GapsAsync(phone, ".exercise form.is-saved .autosave-status [data-state=saved]", ".exercise .field-row:nth-last-of-type(1) label");
        card.Above.Should().BeInRange(10, 18);
        card.Below.Should().BeInRange(10, 18);

        await phone.StartSessionAsync(template);
        var row = phone.Page.Locator(".rows.working .set-row").First;
        await phone.LogSetAsync(row, "60", "10");
        await phone.Page.Locator(".set-row.done").First.WaitForAsync();
        await row.Locator("input[name=weightKg]").FillAsync("62.5");
        await phone.Page.Locator(".large-title").TapAsync();
        var set = await GapsAsync(phone, ".set-row.is-saved .set-save [data-state=saved]", ".set-row.is-saved .set-n");
        set.Above.Should().BeInRange(8, 18);
        set.Below.Should().BeInRange(8, 18);
        phone.ShouldHaveNoErrors();
    }
}
