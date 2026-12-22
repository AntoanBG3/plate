using FluentAssertions;

namespace Plate.E2E.Tests;

/// <summary>
/// The five ways to add food are tabs on one page: words with a bar under the selected one. Switching changes the
/// page's contents in place; the title and the tabs hold still and the bar glides.
/// </summary>
public class ModeTabsTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    [Theory]
    [InlineData(E2EFixture.WebKit, 320, true)]
    [InlineData(E2EFixture.WebKit, 320, false)]
    public async Task Every_mode_fits_on_one_line_and_is_easy_to_tap(string browser, int width, bool bulgarian)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, width);
        await phone.WithTargetsAsync(app, bulgarian);

        await phone.GoAsync("/food/add");

        var tabs = await phone.Page.EvaluateAsync<TabBox[]>("""
            () => [...document.querySelectorAll(".mode-tabs .mode-tab")].map((t) => {
                const box = t.getBoundingClientRect();
                const label = t.querySelector("span").getBoundingClientRect();
                const middle = box.top + box.height / 2;
                const centre = label.left + label.width / 2;
                const mine = (x, y) => t.contains(document.elementFromPoint(Math.min(Math.max(x, 1), innerWidth - 1), y));
                return {
                    text: t.textContent.trim(), left: box.left, right: box.right, height: box.height,
                    labelWidth: label.width, labelHeight: label.height, lineHeight: parseFloat(getComputedStyle(t).lineHeight),
                    // What a finger lands on 21 px above, below and to either side of the middle of the word.
                    tall: [middle - 21, middle + 21].every((y) => mine(centre, y)),
                    wide: [centre - 21, centre + 21].every((x) => mine(x, middle)),
                    gapAfter: t.nextElementSibling ? t.nextElementSibling.getBoundingClientRect().left - box.right : 0,
                };
            })
            """);

        tabs.Should().HaveCount(5);
        foreach (var tab in tabs)
        {
            tab.LabelWidth.Should().BeLessThanOrEqualTo(tab.Right - tab.Left + 0.5, $"\"{tab.Text}\" fits in its tab");
            tab.LabelHeight.Should().BeLessThan(tab.LineHeight * 1.5, $"\"{tab.Text}\" stays on one line");
            tab.Height.Should().BeGreaterThanOrEqualTo(44, $"\"{tab.Text}\" is tall enough to tap");
            tab.Tall.Should().BeTrue($"\"{tab.Text}\" takes a tap anywhere in its 44 px of height");
            tab.Wide.Should().BeTrue($"\"{tab.Text}\" takes a tap 21 px to either side of its middle");
            tab.GapAfter.Should().BeLessThan(1, $"no tap lands between \"{tab.Text}\" and the next tab");
        }
        tabs.Zip(tabs.Skip(1)).Should().OnlyContain(pair => pair.First.Right <= pair.Second.Left + 0.5, "the words don't run into each other");
        tabs[0].Left.Should().BeGreaterThanOrEqualTo(0);
        tabs[^1].Right.Should().BeLessThanOrEqualTo(width, "the row fits the screen");
        (await phone.Page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= window.innerWidth")).Should().BeTrue("nothing scrolls sideways");
        phone.ShouldHaveNoErrors();
    }

    private const string WatchNav = "() => document.addEventListener('gym:page', (e) => { window.__nav = e.detail.nav; }, { once: true })";

    private static string Today() =>
        Plate.Core.Time.UserClock.Today(DateTimeOffset.UtcNow, Plate.Core.Domain.UserProfile.DefaultTimeZoneId).ToString("yyyy-MM-dd");

    [Fact]
    public async Task A_read_that_fails_comes_back_in_place_at_the_same_address()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        await phone.GoAsync($"/food/add?date={Today()}&meal=Lunch");
        var address = phone.Page.Url;
        var titleBefore = await Phone.BoxAsync(phone.Page.Locator(".large-title"));
        var entries = await phone.Page.EvaluateAsync<int>("history.length");
        // Longer than the server accepts; the field's own limit only stops typing.
        await phone.Page.EvaluateAsync("() => { document.getElementById('text').value = 'a'.repeat(1001); }");
        await phone.Page.EvaluateAsync(WatchNav);

        await phone.NavigateByAsync(() => phone.Page.Locator("form[action='/food/parse'] button[type=submit]").TapAsync());

        (await phone.Page.EvaluateAsync<string>("window.__nav")).Should().Be("same", "the page it was sent from is shown again, with the error");
        (await phone.Page.Locator(".banner.is-error").IsVisibleAsync()).Should().BeTrue();
        phone.Page.Url.Should().Be(address, "the form's own address answers a POST only");
        (await phone.Page.EvaluateAsync<int>("history.length")).Should().Be(entries);
        (await phone.Page.InputValueAsync("#text")).Should().HaveLength(1001, "nothing typed is lost");
        (await Phone.BoxAsync(phone.Page.Locator(".large-title"))).Y.Should().Be(titleBefore.Y);
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task Back_after_trying_other_modes_leaves_the_page()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        await phone.GoAsync("/food");
        await phone.TapAsync("#meal-breakfast .fd-add");
        await phone.NavigateByAsync(() => phone.TapAsync("#add-sheet-breakfast a[href*='tab=text']"));
        await phone.NavigateByAsync(() => phone.TapAsync(".mode-tabs a[href*='tab=search']"));
        await phone.NavigateByAsync(() => phone.TapAsync(".mode-tabs a[href*='tab=recent']"));
        phone.Page.Url.Should().Contain("tab=recent");

        await phone.NavigateByAsync(() => phone.Page.GoBackAsync());

        new Uri(phone.Page.Url).AbsolutePath.Should().Be("/food", "a mode is a choice on the page, not a step to go back through");
        phone.ShouldHaveNoErrors();
    }

    // Playwright fills this from the page's object, so it needs settable properties and no constructor.
    private sealed class TabBox
    {
        public string Text { get; set; } = "";
        public double Left { get; set; }
        public double Right { get; set; }
        public double Height { get; set; }
        public double LabelWidth { get; set; }
        public double LabelHeight { get; set; }
        public double LineHeight { get; set; }
        public bool Tall { get; set; }
        public bool Wide { get; set; }
        public double GapAfter { get; set; }
    }
}
