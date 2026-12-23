using FluentAssertions;

namespace Plate.E2E.Tests;

/// <summary>The layout on a tablet and a computer (SPEC 14.11): two columns, and the navigation at the bottom or on the left.</summary>
public class WideScreenTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    private static readonly string[] WithColumns =
        ["/today", "/train", "/food", "/progress", "/settings", "/progress/analysis", "/progress/report", "/food/menu"];

    // Where the parts of the page are: how many columns its sections stand in, and whether the navigation is beside it.
    private const string Measure = """
        () => {
            const lefts = [...document.querySelectorAll(".columns > *")].map((e) => Math.round(e.getBoundingClientRect().left));
            const nav = document.querySelector(".tabbar").getBoundingClientRect();
            const page = document.getElementById("main").getBoundingClientRect();
            return [new Set(lefts).size, nav.right <= page.left ? 1 : 0, nav.top > 600 ? 1 : 0, document.documentElement.scrollWidth - window.innerWidth];
        }
        """;

    [Theory]
    [InlineData(E2EFixture.Chromium, 390, 1, false)]
    [InlineData(E2EFixture.WebKit, 768, 2, false)]
    [InlineData(E2EFixture.Chromium, 1024, 2, true)]
    [InlineData(E2EFixture.WebKit, 1280, 2, true)]
    public async Task Sections_stand_in_two_columns_and_the_navigation_moves_to_the_side(string browser, int width, int columns, bool side)
    {
        await using var screen = await app.SignedInPhoneAsync(browser, width);
        await screen.WithTargetsAsync(app, bulgarian: true);
        foreach (var path in WithColumns)
        {
            await screen.GoAsync(path);
            var found = await screen.Page.EvaluateAsync<int[]>(Measure);
            found[0].Should().Be(columns, $"{path} at {width} px has {columns} columns");
            found[1].Should().Be(side ? 1 : 0, $"the navigation of {path} at {width} px");
            found[2].Should().Be(side ? 0 : 1, $"the navigation of {path} at {width} px");
            found[3].Should().BeLessThanOrEqualTo(0, $"{path} at {width} px does not scroll sideways");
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
