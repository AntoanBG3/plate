using FluentAssertions;

namespace Plate.E2E.Tests;

public class AutofocusTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    // Check focus before the click finishes, while Safari can still bring up the keyboard.
    // Typing that early must reach the form even when its markup comes from the server.
    private static Task TypeDuringTapAsync(Phone phone, string selector, string value) =>
        phone.Page.EvaluateAsync("""
            ([selector, value]) => window.addEventListener("click", () => {
                const field = document.activeElement;
                if (field.matches(selector)) field.value = value;
            }, { once: true })
            """, new[] { selector, value });

    [Theory]
    [InlineData(E2EFixture.Chromium, "text", "#text")]
    [InlineData(E2EFixture.WebKit, "text", "#text")]
    [InlineData(E2EFixture.Chromium, "search", "input[name=q]")]
    [InlineData(E2EFixture.WebKit, "search", "input[name=q]")]
    public async Task Tapping_the_active_tab_refocuses_without_clearing_the_draft(string browser, string tab, string selector)
    {
        await using var phone = await app.SignedInPhoneAsync(browser);
        await phone.GoAsync($"/food/add?meal=Lunch&tab={tab}");
        var field = phone.Page.Locator(selector);
        await field.FillAsync("oats");
        await field.BlurAsync();
        await phone.TapAsync(".mode-tabs [aria-current=page]");
        (await field.EvaluateAsync<bool>("el => el === document.activeElement")).Should().BeTrue();
        (await field.InputValueAsync()).Should().Be("oats");
        phone.ShouldHaveNoErrors();
    }

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task Meal_descriptions_accept_multiple_lines_from_the_sheet_type_tab_and_today(string browser)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, ai: true);
        const string meal = "200 g rice\n2 eggs";

        async Task DescribeAsync(string link)
        {
            await TypeDuringTapAsync(phone, "textarea", meal);
            await phone.NavigateByAsync(() => phone.TapAsync(link));
            (await phone.Page.InputValueAsync("#text")).Should().Be(meal);
            (await phone.Page.Locator("#text:focus").CountAsync()).Should().Be(1);
        }

        await phone.GoAsync("/food");
        await phone.TapAsync("#meal-breakfast .fd-add");
        await DescribeAsync("#add-sheet-breakfast a[href*='tab=text']");
        await phone.NavigateByAsync(() => phone.TapAsync(".mode-tabs a[href*='tab=barcode']"));
        (await phone.Page.Locator("input:focus, textarea:focus").CountAsync()).Should().Be(0);
        await DescribeAsync(".mode-tabs a[href*='tab=text']");
        await phone.GoAsync("/today");
        await DescribeAsync("a[href^='/food/add']");
        phone.ShouldHaveNoErrors();
    }

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task Quick_add_takes_calories_during_the_tap(string browser)
    {
        await using var phone = await app.SignedInPhoneAsync(browser);
        await phone.GoAsync("/food");
        await phone.TapAsync("#meal-lunch .fd-add");
        await TypeDuringTapAsync(phone, "input[inputmode=decimal]", "550");
        await phone.TapAsync("#add-sheet-lunch [data-sheet-open='quick-sheet']");
        (await phone.Page.InputValueAsync("#quick-kcal")).Should().Be("550");
        (await phone.Page.Locator("#quick-kcal:focus").CountAsync()).Should().Be(1);
        await phone.NavigateByAsync(() => phone.TapAsync("#quick-sheet button[type=submit]"));
        (await phone.Page.InnerTextAsync("#meal-lunch")).Should().Contain("550");
        phone.ShouldHaveNoErrors();
    }

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task Exercise_search_filters_immediately_and_back_does_not_open_the_keyboard(string browser)
    {
        await using var phone = await app.SignedInPhoneAsync(browser);
        var template = await phone.CreateTemplateAsync(app, "Upper", "Bench press");
        await phone.GoAsync($"/train/templates/{template}");
        await TypeDuringTapAsync(phone, "input[type=search]", "Lat pulldown");
        await phone.NavigateByAsync(() => phone.TapAsync("a[href$='/add-exercise']"));
        (await phone.Page.Locator("input[data-filter]").InputValueAsync()).Should().Be("Lat pulldown");
        (await phone.Page.Locator("input[data-filter]:focus").CountAsync()).Should().Be(1);
        (await phone.Page.Locator("[data-filter-item]:visible").CountAsync()).Should().Be(1);
        await phone.NavigateByAsync(() => phone.Page.GoBackAsync());
        (await phone.Page.Locator("input:focus, textarea:focus").CountAsync()).Should().Be(0);
        phone.ShouldHaveNoErrors();
    }

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task New_measurements_templates_and_custom_exercises_start_in_the_right_field(string browser)
    {
        await using var phone = await app.SignedInPhoneAsync(browser);
        await phone.GoAsync("/progress/measurements");
        await TypeDuringTapAsync(phone, "input[inputmode=decimal]", "72.5");
        await phone.NavigateByAsync(() => phone.TapAsync("a[href$='/measurements/new']"));
        (await phone.Page.InputValueAsync("#weightKg")).Should().Be("72.5");

        await phone.GoAsync("/train");
        await TypeDuringTapAsync(phone, "input[type=text]", "Upper A");
        await phone.NavigateByAsync(() => phone.TapAsync("a[href='/train/templates']"));
        (await phone.Page.InputValueAsync("#name")).Should().Be("Upper A");

        await phone.GoAsync("/settings/exercises");
        await TypeDuringTapAsync(phone, "input[type=text]", "Sled pull");
        await phone.NavigateByAsync(() => phone.TapAsync("a[href$='/exercises/new']"));
        (await phone.Page.InputValueAsync("#name")).Should().Be("Sled pull");
        phone.ShouldHaveNoErrors();
    }
}
