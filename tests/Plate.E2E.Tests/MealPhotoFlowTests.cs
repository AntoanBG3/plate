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

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task A_photo_is_taken_from_the_add_menu_itself(string browser)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, width: 320, ai: true);
        await phone.WithTargetsAsync(app, bulgarian: true);
        await phone.GoAsync("/food");
        await phone.TapAsync("#meal-dinner .fd-add");
        var tile = phone.Page.Locator("#add-sheet-dinner [data-photo-button]");
        await tile.WaitForAsync();
        (await Phone.BoxAsync(tile)).Height.Should().BeGreaterThanOrEqualTo(44);
        (await tile.InnerTextAsync()).Should().Contain("Снимай храната").And.Contain("не се пази", "it is said before the photo is taken");

        await phone.Page.Locator("#add-sheet-dinner [data-photo]").SetInputFilesAsync(Fixture("label.jpg"));
        await phone.Page.WaitForURLAsync("**/food/review/**");
        await phone.NavigateByAsync(() => phone.Page.Locator("[data-review-save]").TapAsync());
        (await phone.Page.Locator("#meal-dinner").InnerTextAsync()).Should().Contain("Банани").And.Contain("120 г");
        phone.ShouldHaveNoErrors();
    }

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task A_photo_without_food_says_so_over_the_open_menu(string browser)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, width: 320, ai: true);
        await phone.WithTargetsAsync(app, bulgarian: true);
        await phone.GoAsync("/food");
        await phone.TapAsync("#meal-snack .fd-add");
        var tile = phone.Page.Locator("#add-sheet-snack [data-photo-button]");
        await tile.WaitForAsync();
        var height = (await Phone.BoxAsync(tile)).Height;

        await phone.Page.Locator("#add-sheet-snack [data-photo]").SetInputFilesAsync(Fixture("label.jpg"));
        await phone.Page.Locator("#add-sheet-snack .fd-photo.is-busy").WaitForAsync();
        (await Phone.BoxAsync(tile)).Height.Should().BeApproximately(height, 0.5f, "nothing below the tile moves while the photo is read");

        await phone.Page.Locator("#toast").WaitForAsync();
        await phone.Page.WaitForFunctionAsync("""
            () => {
                const toast = document.getElementById("toast"), box = toast.getBoundingClientRect();
                return toast.contains(document.elementFromPoint(box.x + box.width / 2, box.y + box.height / 2));
            }
            """, null, new() { Timeout = 5000 });
        (await phone.Page.Locator("#toast").InnerTextAsync()).Should().Contain("Снимката не можа да се разчете");
        (await phone.Page.Locator("#add-sheet-snack .fd-photo.is-busy").CountAsync()).Should().Be(0, "another photo can be taken");
    }

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task The_tile_stays_centred_while_the_photo_is_read(string browser)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, ai: true);
        await phone.WithTargetsAsync(app, bulgarian: true);
        await phone.GoAsync("/food");
        await phone.TapAsync("#meal-snack .fd-add");
        var tile = phone.Page.Locator("#add-sheet-snack [data-photo-button]");
        await tile.WaitForAsync();
        var height = (await Phone.BoxAsync(tile)).Height;

        var measured = new TaskCompletionSource();
        await phone.Page.RouteAsync("**/food/photo", async route =>
        {
            await measured.Task;
            await route.AbortAsync();
        });
        await phone.Page.Locator("#add-sheet-snack [data-photo]").SetInputFilesAsync(Fixture("label.jpg"));
        await phone.Page.Locator("#add-sheet-snack .fd-photo.is-busy").WaitForAsync();
        var busyHeight = (await Phone.BoxAsync(tile)).Height;
        var offset = await phone.Page.EvaluateAsync<double>("""
            () => {
                const box = (part) => document.querySelector(`#add-sheet-snack .fd-photo ${part}`).getBoundingClientRect();
                const icon = box(".fd-photo-icon");
                return (box(".fd-photo-title").top + box(".thinking").bottom) / 2 - (icon.top + icon.bottom) / 2;
            }
            """);
        measured.SetResult();
        await phone.Page.Locator("#add-sheet-snack .fd-photo:not(.is-busy)").WaitForAsync();

        busyHeight.Should().BeApproximately(height, 0.5f, "nothing below the tile moves while the photo is read");
        offset.Should().BeApproximately(0, 1, "the title and the line under it are centred beside the icon");
    }
}
