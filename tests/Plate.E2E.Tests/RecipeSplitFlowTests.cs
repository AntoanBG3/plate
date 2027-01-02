using FluentAssertions;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Core.Time;
using Plate.Web.Tests;

namespace Plate.E2E.Tests;

public class RecipeSplitFlowTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    [Theory]
    [MemberData(nameof(PhoneLayouts.Cases), MemberType = typeof(PhoneLayouts))]
    public async Task Split_a_recipe_and_restore_it_with_one_undo(string browser, int width, bool bulgarian, Theme theme)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, width: width);
        await phone.SetLayoutAsync(app, bulgarian, theme);
        var page = phone.Page;
        var day = UserClock.Today(DateTimeOffset.UtcNow, UserProfile.DefaultTimeZoneId);
        await using var scope = new UserScope(app.Db, await app.UserIdAsync(phone));
        var dish = await RecipeTests.MusakaAsync(scope, cooked: 1100);
        await scope.FoodLog.AddAsync([new(day, Meal.Dinner, dish.Name, 550, dish.Per100(), dish.Id, EntrySource.Search)], default);
        await page.SetViewportSizeAsync(width, 560);
        await phone.GoAsync("/food");
        var rows = page.Locator("#meal-dinner .fd-entry");
        await rows.First.EvaluateAsync("e => window.scrollBy(0, e.getBoundingClientRect().top - 160)");
        await page.WaitForFunctionAsync("s => !document.querySelector(s).closest('.is-pending-rise, .is-rising')", "#meal-dinner .fd-entry");
        var scroll = await page.EvaluateAsync<double>("scrollY");
        scroll.Should().BeGreaterThan(0);
        await phone.NavigateByAsync(() => rows.First.TapAsync());
        var split = page.Locator("form[action$='/split'] button");
        await split.WaitForAsync();
        (await split.Locator(".row-sub").IsVisibleAsync()).Should().BeTrue();
        (await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth")).Should().BeTrue();
        await phone.NavigateByAsync(() => split.TapAsync(), "/food");
        await rows.Nth(2).WaitForAsync();
        (await page.EvaluateAsync<double>("scrollY")).Should().BeApproximately(scroll, 4);
        (await rows.CountAsync()).Should().Be(3);
        (await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth")).Should().BeTrue();
        await phone.NavigateByAsync(() => page.Locator("#toast .toast-action button").TapAsync());
        (await rows.CountAsync()).Should().Be(1);
        (await rows.InnerTextAsync()).Should().Contain(dish.Name);
        phone.ShouldHaveNoErrors();
    }
}
