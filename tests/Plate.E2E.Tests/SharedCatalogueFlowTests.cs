using FluentAssertions;

namespace Plate.E2E.Tests;

/// <summary>An administrator keeping the shared exercises and foods on a phone (SPEC 14.14).</summary>
public class SharedCatalogueFlowTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    private static async Task FitsAsync(Phone phone) =>
        (await phone.Page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= document.documentElement.clientWidth"))
            .Should().BeTrue("nothing runs off the side at 390 px of {0}", phone.Page.Url);

    [Fact]
    public async Task An_administrator_adds_an_exercise_and_a_food_changes_them_and_removes_them()
    {
        await using var phone = await PasswordResetTests.AdminPhoneAsync(app);
        var page = phone.Page;

        // An exercise: added, found with the filter, archived and brought back.
        await phone.GoAsync("/admin/exercises/new");
        await FitsAsync(phone);
        (await page.Locator("#met").IsVisibleAsync()).Should().BeFalse("only cardio has an effort");
        await page.Locator("#nameBg").FillAsync("Бутане на шейна");
        await page.Locator("#name").FillAsync("Sled push");
        await page.Locator("#category").SelectOptionAsync("Cardio");
        // A wrong effort doesn't stand in the way of another kind, where its field can't be seen.
        await page.Locator("#met").FillAsync("90");
        (await page.Locator("form:has(#met)").EvaluateAsync<bool>("form => form.checkValidity()")).Should().BeFalse();
        await page.Locator("#category").SelectOptionAsync("Stretching");
        (await page.Locator("form:has(#met)").EvaluateAsync<bool>("form => form.checkValidity()")).Should().BeTrue();
        await page.Locator("#category").SelectOptionAsync("Cardio");
        await page.Locator("#met").FillAsync("8.5");
        await phone.NavigateByAsync(() => page.Locator("form[data-module=exercise-photo] button[type=submit]").TapAsync());
        await FitsAsync(phone);
        await page.Locator(".search-field input").FillAsync("sled");
        var exercise = page.Locator("#shared-exercises a:visible");
        await phone.NavigateByAsync(() => exercise.TapAsync());
        (await page.Locator("#met").InputValueAsync()).Should().Be("8.5");
        await ConfirmAsync(phone, "Archive exercise");
        var row = page.Locator("#shared-exercises a", new() { HasText = "Sled push" });
        (await row.InnerTextAsync()).Should().Contain("Archived");
        await phone.NavigateByAsync(() => row.TapAsync());
        await phone.NavigateByAsync(() => page.GetByText("Restore exercise").TapAsync());
        await phone.NavigateByAsync(() => row.TapAsync());
        await ConfirmAsync(phone, "Delete exercise");
        (await row.CountAsync()).Should().Be(0);

        // A food: added, found by its brand, changed and deleted.
        await phone.GoAsync("/admin/foods/new");
        await FitsAsync(phone);
        await page.Locator("#name").FillAsync("Lentil stew");
        await page.Locator("#brand").FillAsync("Zornitsa");
        foreach (var (field, value) in new[] { ("kcal", "95"), ("protein", "6"), ("carbs", "12"), ("fat", "2.5") })
        {
            await page.Locator($"#{field}").FillAsync(value);
        }

        await phone.NavigateByAsync(() => page.Locator("main form button[type=submit]").First.TapAsync());
        await FitsAsync(phone);
        (await page.Locator("[rel=next]").BoundingBoxAsync())!.Height.Should().BeGreaterThanOrEqualTo(44);
        await phone.NavigateByAsync(() => page.Locator("[rel=next]").TapAsync());
        (await page.Locator(".pager").InnerTextAsync()).Should().Contain("Page 2 of");
        await page.Locator("input[name=q]").FillAsync("zornitsa stew");
        await page.GetByText("1 food", new() { Exact = true }).WaitForAsync();
        await phone.NavigateByAsync(() => page.Locator("main .list a").TapAsync());
        await page.Locator("#kcal").FillAsync("99");
        await phone.NavigateByAsync(() => page.Locator("main form button[type=submit]").First.TapAsync());
        await phone.GoAsync("/admin/foods?q=zornitsa");
        (await page.Locator("main .list a").InnerTextAsync()).Should().Contain("99 kcal");
        await phone.NavigateByAsync(() => page.Locator("main .list a").TapAsync());
        await ConfirmAsync(phone, "Delete food");
        await phone.GoAsync("/admin/foods?q=zornitsa");
        (await page.Locator("[data-total]").InnerTextAsync()).Should().Be("0 foods");
        phone.ShouldHaveNoErrors();
    }

    private static async Task ConfirmAsync(Phone phone, string button)
    {
        await phone.Page.GetByText(button, new() { Exact = true }).TapAsync();
        await phone.AnimationsDoneAsync("#confirm-sheet .sheet-panel");
        await phone.NavigateByAsync(() => phone.Page.Locator("#confirm-sheet [data-confirm-yes]").TapAsync());
    }
}
