using FluentAssertions;

namespace Plate.E2E.Tests;

/// <summary>A meal photo from the Type tab to the food day (SPEC 6.10).</summary>
public class MealPhotoFlowTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    private static string Fixture(string name) => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "Fixtures", name));

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task A_photo_opens_check_foods_and_saves(string browser)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, width: 320, ai: true);
        await phone.WithTargetsAsync(app, bulgarian: true);
        await phone.GoAsync("/food/add?meal=Lunch&tab=text");
        var button = phone.Page.Locator("[data-photo-button]");
        (await Phone.BoxAsync(button)).Height.Should().BeGreaterThanOrEqualTo(44);
        (await button.InnerTextAsync()).Trim().Should().Be("Снимай храната");

        await phone.Page.Locator("[data-photo]").SetInputFilesAsync(Fixture("label.jpg"));
        await phone.Page.WaitForURLAsync("**/food/review/**");

        (await phone.Page.Locator(".review-typed").InnerTextAsync()).Should().Contain("На снимката").And.Contain("120 г банан");
        (await phone.Page.EvaluateAsync<int>("() => document.documentElement.scrollWidth")).Should().BeLessThanOrEqualTo(320);
        await phone.NavigateByAsync(() => phone.Page.Locator("[data-review-save]").TapAsync());
        new Uri(phone.Page.Url).AbsolutePath.Should().Be("/food");
        (await phone.Page.Locator("#meal-lunch").InnerTextAsync()).Should().Contain("Банани").And.Contain("120 г");
        phone.ShouldHaveNoErrors();
    }
}
