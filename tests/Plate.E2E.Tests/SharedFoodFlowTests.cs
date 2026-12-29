using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;
using Plate.Core.Domain;

namespace Plate.E2E.Tests;

/// <summary>A shared food corrected and then kept for oneself in Your foods (SPEC 7), on a small phone in Bulgarian.</summary>
public class SharedFoodFlowTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    [Theory]
    [InlineData(E2EFixture.Chromium, "3800123456787")]
    [InlineData(E2EFixture.WebKit, "3800123456794")]
    public async Task A_shared_food_is_corrected_and_then_no_longer_shared(string browser, string barcode)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, width: 320);
        await phone.WithTargetsAsync(app, bulgarian: true);
        var userId = await app.UserIdAsync(phone);
        await using var db = app.Db.CreateContext(userId);
        var food = new FoodItem
        {
            Name = "Кисело мляко от село с високо съдържание на протеин", Barcode = barcode, AddedByUserId = userId, Source = FoodSource.Manual,
            KcalPer100g = 620, ProteinPer100g = 3.2m, CarbsPer100g = 4.1m, FatPer100g = 3.6m, Category = FoodCategory.DairyAndEggs,
        };
        db.FoodItems.Add(food);
        await db.SaveChangesAsync();
        var path = $"/settings/foods/{food.Id}";
        ILocator Row() => phone.Page.Locator($"main a[href='{path}']");

        await phone.FitsAsync("/settings/foods");
        (await Row().TextContentAsync()).Should().Contain("Споделена");
        await phone.FitsAsync(path);
        await Assertions.Expect(phone.Page.Locator("main form").First).ToContainTextAsync(barcode);
        await Assertions.Expect(phone.Page.Locator("main")).ToContainTextAsync("Промяната важи за всички");
        await phone.Page.FillAsync("#kcal", "62");
        await phone.NavigateByAsync(() => phone.TapAsync("main form button[type=submit]"), "/settings/foods");
        (await Row().TextContentAsync()).Should().Contain("62 ккал").And.Contain("Споделена");

        await phone.NavigateByAsync(() => Row().TapAsync(), path);
        await phone.TapAsync("form[action$='/stop-sharing'] button");
        await Assertions.Expect(phone.Page.Locator("#confirm-sheet")).ToContainTextAsync("Да спре ли споделянето");
        await phone.NavigateByAsync(() => phone.TapAsync("#confirm-sheet [data-confirm-yes]"), "/settings/foods");
        (await phone.Page.Locator(".banner").TextContentAsync()).Should().Contain("Вече само ти виждаш тази храна.");
        (await Row().TextContentAsync()).Should().NotContain("Споделена");
        await phone.NavigateByAsync(() => Row().TapAsync(), path);
        (await phone.Page.InputValueAsync("#barcode")).Should().Be(barcode);

        (await db.FoodItems.AsNoTracking().SingleAsync(f => f.Id == food.Id)).Should().BeEquivalentTo(new { KcalPer100g = 62m, OwnerUserId = userId });
        phone.ShouldHaveNoErrors();
    }
}
