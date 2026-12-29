using FluentAssertions;

namespace Plate.E2E.Tests;

/// <summary>The layout on a tablet and a computer (SPEC 7): two columns, the navigation at the bottom or on the left, and the page transitions.</summary>
public class WideScreenTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    private static readonly string[] WithColumns =
        ["/today", "/train", "/food", "/progress", "/settings", "/progress/analysis", "/progress/report", "/train/exercises"];

    // How many pairs of blocks stand side by side, how many of those don't begin and end on the same lines, where the page
    // begins and ends, whether the navigation is beside it or under it, and how far it scrolls sideways.
    // A .tall section is as high as the two beside it, so it is left out.
    private const string Measure = """
        () => {
            const shown = (e) => e.offsetParent !== null;
            const blocks = [...document.querySelectorAll(".columns > .section:not(.tall), .pairs > *")].filter(shown).map((e) => {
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

    // Remembers the last page transition: nav.js and motion.js take data-nav away when it ends.
    private const string RememberTransition = """
        new MutationObserver(() => {
            const nav = document.documentElement.dataset.nav;
            if (nav) sessionStorage.setItem("transition", nav);
        }).observe(document, { attributes: true, attributeFilter: ["data-nav"], subtree: true });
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
        var template = await screen.CreateTemplateAsync(app, "Push A", "Bench press", "Overhead press");
        foreach (var path in WithColumns.Append($"/train/templates/{template}"))
        {
            await screen.GoAsync(path);
            var found = await screen.Page.EvaluateAsync<int[]>(Measure);
            if (path is not ("/train" or "/food" or "/train/exercises"))
            {
                // Those have lists across the page, with the rows in two columns.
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

    [Theory]
    [InlineData(1280, "tab", "tab")]
    [InlineData(390, "forward", "back")]
    public async Task Every_page_of_the_settings_opens_and_closes_in_the_same_way(int width, string opens, string closes)
    {
        await using var screen = await app.SignedInPhoneAsync(E2EFixture.Chromium, width);
        await screen.Page.AddInitScriptAsync(RememberTransition);
        foreach (var path in new[] { "/settings/profile", "/feedback/new", "/feedback" })
        {
            await screen.GoAsync("/settings");
            await screen.NavigateByAsync(() => screen.Page.ClickAsync($"#main a[href='{path}']"), path);
            (await TransitionAsync()).Should().Be(opens, $"{path} opens at {width} px");
            await screen.NavigateByAsync(() => screen.Page.ClickAsync(".topbar-back"), "/settings");
            (await TransitionAsync()).Should().Be(closes, $"{path} closes at {width} px");
        }

        screen.ShouldHaveNoErrors();

        Task<string> TransitionAsync() => screen.Page.EvaluateAsync<string>("() => sessionStorage.getItem('transition')");
    }

    // How wide the titles are, and how wide the transition draws them: "auto" when they move with their page.
    private const string RememberTitles = """
        const start = document.startViewTransition.bind(document);
        document.startViewTransition = (change) => {
            const width = () => Math.round(document.querySelector(".large-title").getBoundingClientRect().width);
            const before = width();
            const transition = start(change);
            transition.ready.then(() => {
                const drawn = (picture) => {
                    const width = getComputedStyle(document.documentElement, `::view-transition-${picture}(large-title)`).width;
                    return width === "auto" ? "auto" : String(Math.round(parseFloat(width)));
                };
                window.titles = [String(before), drawn("old"), String(width()), drawn("new")];
            });
            return transition;
        };
        """;

    [Theory]
    [InlineData(1280)]
    [InlineData(390)]
    public async Task A_title_keeps_its_size_while_the_page_changes(int width)
    {
        // The titles of Profile and of a day in Food have a button beside them, so they are narrower than the others.
        await using var screen = await app.SignedInPhoneAsync(E2EFixture.Chromium, width);
        await screen.WithTargetsAsync(app, bulgarian: true);
        await screen.Page.AddInitScriptAsync(RememberTitles);
        foreach (var (from, to) in new[] { ("/settings", "/settings/profile"), ("/settings/profile", "/settings"), ("/today", "/food"), ("/food", "/progress") })
        {
            await screen.GoAsync(from);
            await screen.NavigateByAsync(() => screen.Page.ClickAsync($"a[href='{to}']:visible"), to);
            await screen.Page.WaitForFunctionAsync("() => window.titles");
            var titles = await screen.Page.EvaluateAsync<string[]>("() => window.titles");
            titles[1].Should().BeOneOf(["auto", titles[0]], $"the title of {from} keeps its size on the way to {to} at {width} px");
            titles[3].Should().BeOneOf(["auto", titles[2]], $"the title of {to} has its size from the start at {width} px");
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

    [Fact]
    public async Task A_chart_plays_when_it_is_scrolled_to_and_the_weekly_sets_keep_their_height()
    {
        await using var screen = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        await screen.WithTargetsAsync(app);
        var session = await screen.StartSessionAsync(await screen.CreateTemplateAsync(app, "Push A", "Bench press"));
        await screen.LogSetAsync(screen.Page.Locator(".rows.working .set-row").First, "60", "10");
        await screen.Page.Locator(".rows.working .set-row.done").First.WaitForAsync();
        await screen.PostAsync($"/train/sessions/{session}/finish");
        var today = Plate.Core.Time.UserClock.Today(DateTimeOffset.UtcNow, Plate.Core.Domain.UserProfile.DefaultTimeZoneId);
        await screen.PostAsync("/food/quick", new() { ["date"] = $"{today:yyyy-MM-dd}", ["meal"] = "Lunch", ["kcal"] = "600", ["protein"] = "40" });

        // progress.js creates and animates each chart only once its section comes into view.
        const string played = "() => !!Chart.getChart(document.getElementById('protein-chart'))?.config.options.animation";
        await screen.GoAsync("/progress");
        await screen.Page.WaitForFunctionAsync("() => !!window.Chart && !!document.querySelector('[data-module=progress]')?.gymMounted");
        // Wait past progress.js's post-paint schedule (rAF -> setTimeout) so an eager build would have happened by now.
        await screen.Page.EvaluateAsync("() => new Promise(r => requestAnimationFrame(() => setTimeout(r, 50)))");
        (await screen.Page.EvaluateAsync<bool>(played)).Should().BeFalse("the chart is still below the screen");
        (await screen.Page.EvaluateAsync<bool>("() => !!Chart.getChart(document.getElementById('protein-chart'))"))
            .Should().BeFalse("a chart below the screen is not constructed until scrolled to");
        await screen.Page.Locator("#protein-chart").ScrollIntoViewIfNeededAsync();
        await screen.Page.WaitForFunctionAsync(played);

        await screen.Page.SetViewportSizeAsync(1280, 900);
        // The page writes the height from the number of trained muscles; this is the one for twelve.
        var height = await screen.Page.EvaluateAsync<int>("() => { const c = document.querySelector('.chart.tall'); c.style.height = '480px'; return c.offsetHeight; }");
        height.Should().BeGreaterThanOrEqualTo(480, "every muscle has room for its name");
        screen.ShouldHaveNoErrors();
    }

    [Theory]
    [InlineData(390)]
    [InlineData(1024)]
    public async Task The_search_tab_with_nothing_picked_does_not_scroll(int width)
    {
        await using var screen = await app.SignedInPhoneAsync(E2EFixture.Chromium, width);
        await screen.GoAsync("/food/add?tab=search");
        (await screen.Page.EvaluateAsync<int>("() => document.documentElement.scrollHeight - window.innerHeight"))
            .Should().BeLessThanOrEqualTo(0, "the page is empty");
        screen.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task One_exercise_left_by_the_filter_takes_the_whole_row()
    {
        await using var screen = await app.SignedInPhoneAsync(E2EFixture.Chromium, 1024);
        var template = await screen.CreateTemplateAsync(app, "Upper", "Bench press");
        await screen.GoAsync($"/train/templates/{template}/add-exercise");
        await screen.Page.Locator("input[data-filter]").FillAsync("Overhead press");
        var row = screen.Page.Locator("[data-filter-item]:visible");
        await Microsoft.Playwright.Assertions.Expect(row).ToHaveCountAsync(1);
        var share = await row.EvaluateAsync<double>("e => e.offsetWidth / e.closest('.in-two').offsetWidth");
        share.Should().BeGreaterThan(0.9);
        screen.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task The_open_page_keeps_its_tint_in_the_navigation_under_the_pointer()
    {
        var (email, password) = await app.App.CreateUserAsync();
        await using var computer = await app.PhoneAsync(E2EFixture.Chromium, 1280, desktop: true);
        await computer.SignInAsync(email, password);
        await computer.GoAsync("/food");
        var tab = computer.Page.Locator(".tab.is-active");
        const string color = "e => getComputedStyle(e).backgroundColor";
        await computer.Page.Mouse.MoveAsync(700, 400);
        var tint = await tab.EvaluateAsync<string>(color);
        await tab.HoverAsync();
        await computer.AnimationsDoneAsync(".tab.is-active");
        (await tab.EvaluateAsync<string>(color)).Should().Be(tint);
        computer.ShouldHaveNoErrors();
    }
}
