using FluentAssertions;

namespace Plate.E2E.Tests;

/// <summary>The layout on a tablet and a computer (SPEC 14.11): two columns, and the navigation at the bottom or on the left.</summary>
public class WideScreenTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    private static readonly string[] WithColumns =
        ["/today", "/train", "/food", "/progress", "/settings", "/progress/analysis", "/progress/report", "/food/menu"];

    // How many pairs of blocks stand side by side, how many of those don't begin and end on the same lines, where the page
    // begins and ends, whether the navigation is beside it or under it, and how far it scrolls sideways.
    // A .tall section is as high as the two beside it, so it is left out.
    private const string Measure = """
        () => {
            const shown = (e) => e.offsetParent !== null;
            const blocks = [...document.querySelectorAll(".columns > .section:not(.tall), .fd-meals > *")].filter(shown).map((e) => {
                const cards = [...e.querySelectorAll(":scope > .card, :scope > .list, :scope > .fd-card, :scope > .stack > *")].filter(shown);
                const all = (cards.length ? cards : [e]).map((c) => c.getBoundingClientRect());
                return { left: all[0].left, right: all[0].right, top: all[0].top, bottom: all.at(-1).bottom };
            });
            let pairs = 0, uneven = 0;
            for (const a of blocks) {
                for (const b of blocks) {
                    if (a.right > b.left || a.top >= b.bottom || b.top >= a.bottom) continue;
                    pairs++;
                    if (Math.abs(a.top - b.top) > 1 || Math.abs(a.bottom - b.bottom) > 1) uneven++;
                }
            }
            const nav = document.querySelector(".tabbar").getBoundingClientRect();
            const page = document.getElementById("main").getBoundingClientRect();
            return [pairs, uneven, Math.round(page.left), Math.round(page.right), nav.right <= page.left ? 1 : 0, nav.top > 600 ? 1 : 0,
                document.documentElement.scrollWidth - window.innerWidth];
        }
        """;

    [Theory]
    [InlineData(E2EFixture.Chromium, 390, false, false)]
    [InlineData(E2EFixture.WebKit, 768, true, false)]
    [InlineData(E2EFixture.Chromium, 1024, true, true)]
    [InlineData(E2EFixture.WebKit, 1280, true, true)]
    public async Task Cards_side_by_side_begin_and_end_together_and_every_page_is_equally_wide(string browser, int width, bool columns, bool side)
    {
        await using var screen = await app.SignedInPhoneAsync(browser, width);
        await screen.WithTargetsAsync(app, bulgarian: true);
        await screen.GoAsync("/settings/profile");
        var form = await screen.Page.EvaluateAsync<int[]>(Measure);
        foreach (var path in WithColumns)
        {
            await screen.GoAsync(path);
            var found = await screen.Page.EvaluateAsync<int[]>(Measure);
            if (path != "/train")
            {
                // Training has one list across the page, with its rows in two columns.
                (found[0] > 0).Should().Be(columns && path != "/progress/analysis", $"{path} at {width} px has cards side by side");
            }

            found[1].Should().Be(0, $"the cards side by side in {path} at {width} px begin and end on the same lines");
            found[2..4].Should().Equal(form[2..4], $"{path} at {width} px is as wide as a form");
            found[4].Should().Be(side ? 1 : 0, $"the navigation of {path} at {width} px");
            found[5].Should().Be(side ? 0 : 1, $"the navigation of {path} at {width} px");
            found[6].Should().BeLessThanOrEqualTo(0, $"{path} at {width} px does not scroll sideways");
        }

        screen.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task On_a_computer_a_sheet_and_the_top_bar_stay_beside_the_navigation()
    {
        var (email, password) = await app.App.CreateUserAsync();
        await using var computer = await app.PhoneAsync(E2EFixture.Chromium, 1280, desktop: true);
        await computer.SignInAsync(email, password);
        await computer.NavigateByAsync(() => computer.Page.ClickAsync(".tabbar a[href='/food']"), "/food");
        await computer.Page.Locator("[data-sheet-open='add-sheet-lunch']").ClickAsync();
        await computer.AnimationsDoneAsync("#add-sheet-lunch .sheet-panel");

        var nav = await Phone.BoxAsync(computer.Page.Locator(".tabbar"));
        foreach (var part in new[] { "#add-sheet-lunch .sheet-panel", ".topbar" })
        {
            var box = await Phone.BoxAsync(computer.Page.Locator(part));
            box.X.Should().BeGreaterThanOrEqualTo(nav.X + nav.Width, $"{part} is not over the navigation");
            (box.X + box.Width / 2).Should().BeApproximately((nav.X + nav.Width + 1280) / 2, 1, $"{part} is in the middle of what the navigation leaves");
        }

        computer.ShouldHaveNoErrors();
    }
}
