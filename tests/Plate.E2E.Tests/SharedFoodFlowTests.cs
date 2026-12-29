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
    [Theory]
    [InlineData(E2EFixture.Chromium, "3800123456800")]
    [InlineData(E2EFixture.WebKit, "3800123456817")]
    public async Task Another_users_food_is_reported_or_corrected_for_oneself(string browser, string barcode)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, width: 320);
        await phone.WithTargetsAsync(app, bulgarian: true);
        var userId = await app.UserIdAsync(phone);
        await using var db = app.Db.CreateContext(userId);
        var food = new FoodItem
        {
            Name = "Кисело мляко от село", Barcode = barcode, AddedByUserId = "someone-else", Source = FoodSource.Manual,
            KcalPer100g = 620, ProteinPer100g = 3.2m, CarbsPer100g = 4.1m, FatPer100g = 3.6m, Category = FoodCategory.DairyAndEggs,
        };
        db.FoodItems.Add(food);
        await db.SaveChangesAsync();
        var today = Plate.Core.Time.UserClock.Today(DateTimeOffset.UtcNow, UserProfile.DefaultTimeZoneId);
        var entry = new FoodLogEntry
        {
            UserId = userId, Date = today, Meal = Meal.Lunch, Description = food.Name, Grams = 100, FoodItemId = food.Id, Source = EntrySource.Barcode,
            Kcal = 620, ProteinG = 3.2m, CarbsG = 4.1m, FatG = 3.6m,
        };
        db.FoodLog.Add(entry);
        await db.SaveChangesAsync();
        var scan = $"/food/barcode?date={today:yyyy-MM-dd}&meal=Lunch&code={barcode}";
        var sheet = phone.Page.Locator("#shared-food-sheet");
        async Task ChooseAsync(string path)
        {
            await phone.TapAsync("[data-sheet-open='shared-food-sheet']");
            await Assertions.Expect(sheet).ToContainTextAsync("Нещо не е наред?");
            var row = sheet.Locator($"a[href^='{path}?']");
            (await row.EvaluateAsync<double>("e => e.offsetHeight")).Should().BeGreaterThanOrEqualTo(44);
            await phone.NavigateByAsync(() => row.TapAsync(), path);
        }

        // Reported from the entry's page.
        await phone.FitsAsync($"/food/entries/{entry.Id}");
        await ChooseAsync("/feedback/new");
        await Assertions.Expect(phone.Page.Locator("main")).ToContainTextAsync(food.Name);
        await phone.Page.FillAsync("#message", "На етикета пише 62 ккал.");
        await phone.NavigateByAsync(() => phone.TapAsync("main form button[type=submit]"), "/feedback");
        await Assertions.Expect(phone.Page.Locator("main")).ToContainTextAsync("На етикета пише 62 ккал.");

        // Corrected for this account from the amount sheet.
        await phone.FitsAsync(scan);
        await ChooseAsync("/settings/foods/new");
        (await phone.Page.InputValueAsync("#barcode")).Should().Be(barcode);
        (await phone.Page.InputValueAsync("#name")).Should().Be(food.Name);
        await phone.Page.FillAsync("#kcal", "62");
        await phone.NavigateByAsync(() => phone.TapAsync("main form button[type=submit]"), "/settings/foods");
        await phone.GoAsync(scan);
        await Assertions.Expect(phone.Page.Locator(".stat-value").First).ToHaveTextAsync("62");
        (await phone.Page.Locator("[data-sheet-open='shared-food-sheet']").CountAsync()).Should().Be(0);

        (await db.FoodItems.AsNoTracking().SingleAsync(f => f.Id == food.Id)).Should().BeEquivalentTo(new { KcalPer100g = 620m, OwnerUserId = (string?)null });
        phone.ShouldHaveNoErrors();
    }
}
