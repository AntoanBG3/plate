using FluentAssertions;

namespace Plate.E2E.Tests;

/// <summary>Layout at phone widths (390 and 320 px): things that must never overlap or overflow (Phase 11).</summary>
public class LayoutTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    private const string LongName = "Upper A — heavy pressing and rowing day with extra arm work";

    private static async Task TopbarFitsAsync(Phone phone, string where)
    {
        // Both keep their place in the bar whether or not the title is showing yet (it fades in once scrolled).
        await phone.Page.EvaluateAsync("() => window.scrollTo(0, 400)");
        // motion.js compacts the bar from an IntersectionObserver, which reports after the scroll. Measured before it
        // ran, the back label could be boxed in the wide layout and the title in the compact one, a pairing never on
        // screen (2026-11-24: 3 of 6 runs at 320 px in Bulgarian). Wait for the bar to match the scroll first.
        await phone.Page.WaitForFunctionAsync("""
            () => {
              const bar = document.querySelector('[data-topbar]');
              const title = document.querySelector('.large-title');
              return !title || bar.classList.contains('is-compact') === (title.getBoundingClientRect().bottom < bar.offsetHeight);
            }
            """);
        await phone.AnimationsDoneAsync(".topbar");
        var back = await Phone.BoxAsync(phone.Page.Locator(".topbar-back"));
        var title = await Phone.BoxAsync(phone.Page.Locator(".topbar-title"));
        Phone.Overlap(back, title).Should().BeFalse($"the back label and the title overlap on {where}");
        var width = phone.Page.ViewportSize!.Width;
        (back.X + back.Width).Should().BeLessThanOrEqualTo(width);
        (title.X + title.Width).Should().BeLessThanOrEqualTo(width);
    }

    [Theory]
    [InlineData(E2EFixture.WebKit, 320)]
    public async Task A_long_title_never_runs_into_the_back_label(string browser, int width)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, width);
        var template = await phone.CreateTemplateAsync(app, LongName, "Bench press", "Barbell row", "Overhead press");
        await phone.GoAsync($"/train/templates/{template}");
        await TopbarFitsAsync(phone, "the template editor");

        var session = await phone.StartSessionAsync(template);
        await phone.GoAsync(new Uri(await phone.PostAsync($"/train/sessions/{session}/finish")).PathAndQuery);
        await TopbarFitsAsync(phone, "the summary");
        phone.ShouldHaveNoErrors();
    }

    // Settings is a hub of rows that each open one page (SPEC 7); every page fits a phone.
    [Theory]
    [InlineData(E2EFixture.Chromium, 320, true)]
    public async Task Settings_pages_open_from_the_hub_and_fit_the_phone(string browser, int width, bool bulgarian)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, width);
        await phone.WithTargetsAsync(app, bulgarian);
        await phone.GoAsync("/settings");

        var rows = await phone.Page.EvaluateAsync<double[]>("() => [...document.querySelectorAll('main .row-link')].map((r) => r.getBoundingClientRect().height)");
        rows.Should().NotBeEmpty().And.OnlyContain(h => h >= 44, "every row is a full touch target");

        foreach (var page in new[] { "profile", "goal", "training", "general", "security", "install" })
        {
            await phone.NavigateByAsync(() => phone.Page.Locator($"main a[href='/settings/{page}']").TapAsync());
            var overflow = await phone.Page.EvaluateAsync<double>("() => document.documentElement.scrollWidth - window.innerWidth");
            overflow.Should().BeLessThanOrEqualTo(0, $"/settings/{page} does not scroll sideways");
            await TopbarFitsAsync(phone, $"/settings/{page}");
            await phone.NavigateByAsync(() => phone.Page.Locator(".topbar-back").TapAsync());
            new Uri(phone.Page.Url).AbsolutePath.Should().Be("/settings");
        }

        phone.ShouldHaveNoErrors();
    }

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task Decimals_show_with_a_dot_under_a_Bulgarian_locale_and_a_typed_comma_is_kept_right(string browser)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, locale: "bg-BG");
        var template = await phone.CreateTemplateAsync(app, "Upper", "Bench press");
        await phone.StartSessionAsync(template);
        await phone.LogSetAsync(phone.Page.Locator(".rows.working .set-row").First, "62,5", "10");
        await phone.Page.Locator(".set-row.done").WaitForAsync();

        (await phone.Page.Locator(".set-row.done input[name=weightKg]").InputValueAsync()).Should().Be("62.5");
        (await phone.Page.Locator(".set-row.done input[name=weightKg]").GetAttributeAsync("type")).Should().Be("text",
            "a number input shows the device's decimal comma, unlike the rest of the app");
        phone.ShouldHaveNoErrors();
    }
}
