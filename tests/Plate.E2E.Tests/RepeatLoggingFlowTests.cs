using Microsoft.EntityFrameworkCore;
using FluentAssertions;
using Plate.Core.Domain;
using Plate.Core.Time;

namespace Plate.E2E.Tests;

/// <summary>Phase 16: log it again faster (SPEC 5.10, 7 Food).</summary>
public class RepeatLoggingFlowTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    private static string Today => UserClock.Today(DateTimeOffset.UtcNow, UserProfile.DefaultTimeZoneId).ToString("yyyy-MM-dd");

    private static string NewEan()
    {
        var digits = Enumerable.Range(0, 12).Select(i => i == 0 ? Random.Shared.Next(1, 10) : Random.Shared.Next(10)).ToArray();
        var sum = digits.Select((d, i) => i % 2 == 0 ? d : d * 3).Sum();
        return string.Concat(digits) + (10 - sum % 10) % 10;
    }

    /// <summary>A shared packaged product with a 40 g serving, as Open Food Facts would give it.</summary>
    private async Task<(string Code, string Name)> ProductAsync()
    {
        var code = NewEan();
        var name = $"Oat bar {code[^5..]}";
        await using var db = app.Db.CreateContext(null);
        db.FoodItems.Add(new FoodItem { Name = name, Barcode = code, KcalPer100g = 400, ProteinPer100g = 10, CarbsPer100g = 60, FatPer100g = 12, DefaultServingGrams = 40, Source = FoodSource.OpenFoodFacts });
        await db.SaveChangesAsync();
        return (code, name);
    }

    [Fact]
    public async Task A_scanned_product_offers_the_amount_logged_last_time()
    {
        var (code, name) = await ProductAsync();
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);

        await phone.GoAsync($"/food/barcode?date={Today}&meal=Lunch&code={code}");
        (await phone.Page.Locator("#grams").InputValueAsync()).Should().Be("40", "never logged: the serving");
        (await phone.Page.Locator("[data-last-time]").CountAsync()).Should().Be(0);
        await phone.Page.Locator("#grams").FillAsync("250");
        await phone.NavigateByAsync(() => phone.Page.Locator("form[action='/food/log-item'] button[type=submit]").First.TapAsync());

        await phone.GoAsync($"/food/barcode?date={Today}&meal=Lunch&code={code}");
        (await phone.Page.Locator("#grams").InputValueAsync()).Should().Be("250");
        (await phone.Page.Locator("[data-last-time]").TextContentAsync())!.Trim().Should().Be("Last time");
        (await phone.Page.Locator("[data-totals]").TextContentAsync()).Should().Contain("1000 kcal");

        await phone.GoAsync($"/food/add?date={Today}&meal=Lunch&tab=search&q={Uri.EscapeDataString(name)}");
        var row = phone.Page.Locator("#search-results form.portion", new() { HasText = name });
        (await row.Locator("input[name=grams]").InputValueAsync()).Should().Be("250");
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task Add_and_scan_another_logs_three_products_into_one_meal()
    {
        var products = new[] { await ProductAsync(), await ProductAsync(), await ProductAsync() };
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);

        for (var i = 0; i < 2; i++)
        {
            await phone.GoAsync($"/food/barcode?date={Today}&meal=Lunch&code={products[i].Code}");
            var another = phone.Page.Locator("button[name=next][value=scan]");
            var box = await Phone.BoxAsync(another);
            box.Height.Should().BeGreaterThanOrEqualTo(44);
            (box.X + box.Width).Should().BeLessThanOrEqualTo(390);
            await phone.NavigateByAsync(() => another.TapAsync());

            phone.Page.Url.Should().Contain("tab=barcode").And.Contain("meal=Lunch").And.Contain($"date={Today}");
            (await phone.Page.Locator(".toast, .banner").AllInnerTextsAsync()).Should().Contain(t => t.Contains($"Added: {products[i].Name}"));
            (await phone.Page.Locator("[data-start]").IsVisibleAsync()).Should().BeTrue("the next scan is one tap away");
        }

        await phone.GoAsync($"/food/barcode?date={Today}&meal=Lunch&code={products[2].Code}");
        await phone.NavigateByAsync(() => phone.Page.Locator("form[action='/food/log-item'] button[type=submit]").First.TapAsync());

        var lunch = await phone.Page.Locator("#meal-lunch").InnerTextAsync();
        lunch.Should().Contain(products[0].Name).And.Contain(products[1].Name).And.Contain(products[2].Name);
        phone.ShouldHaveNoErrors();
    }

    /// <summary>SPEC 5.10 typed suggestions: a food logged before is one tap from the Type tab, with no parse.</summary>
    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task A_food_logged_before_is_suggested_as_it_is_typed(string browser)
    {
        await using var phone = await app.SignedInPhoneAsync(browser);
        await phone.GoAsync($"/food/add?date={Today}&meal=Lunch&tab=text");
        await phone.Page.Locator("#text").FillAsync("200 g cottage cheese");
        await phone.NavigateByAsync(() => phone.Page.Locator("form[action='/food/parse'] button[type=submit]").First.TapAsync());
        var matched = await phone.Page.Locator(".result").First.Locator("textarea[name$='Description']").InputValueAsync();
        await phone.NavigateByAsync(() => phone.Page.Locator("form[action='/food/confirm'] button[type=submit]").Last.TapAsync());

        await phone.GoAsync($"/food/add?date={Today}&meal=Dinner&tab=text");
        var text = phone.Page.Locator("#text");
        await text.PressSequentiallyAsync("cottage");
        var row = phone.Page.Locator("#type-suggestions form.portion");
        await row.WaitForAsync();
        (await row.CountAsync()).Should().Be(1);
        (await row.Locator(".row-title").TextContentAsync())!.Trim().Should().Be(matched);
        (await row.Locator("input[name=grams]").InputValueAsync()).Should().Be("200", "the last amount");

        // Between the text and Read it, on screen at 390 px, with a 44 px Add.
        var card = await Phone.BoxAsync(phone.Page.Locator(".fa-type-card"));
        var rowBox = await Phone.BoxAsync(row);
        var read = await Phone.BoxAsync(phone.Page.Locator("form[action='/food/parse'] button[type=submit]"));
        rowBox.Y.Should().BeGreaterThan(card.Y + card.Height - 1).And.BeLessThan(read.Y);
        (rowBox.X + rowBox.Width).Should().BeLessThanOrEqualTo(390);
        (await Phone.BoxAsync(row.Locator("button[type=submit]"))).Height.Should().BeGreaterThanOrEqualTo(44);

        await text.PressSequentiallyAsync(" cheese 150 g");
        await phone.Page.WaitForFunctionAsync("() => document.querySelector('#type-suggestions input[name=grams]')?.value === '150'");
        await phone.NavigateByAsync(() => row.Locator("button[type=submit]").TapAsync());

        phone.Page.Url.Should().Contain("/food?date=");
        (await phone.Page.Locator("#meal-dinner").InnerTextAsync()).Should().Contain(matched).And.Contain("150 g");
        await using var db = app.Db.CreateContext(null);
        var entry = await db.FoodLog.IgnoreQueryFilters().Where(e => e.Meal == Meal.Dinner && e.Description == matched).OrderByDescending(e => e.Id).FirstAsync();
        (entry.Grams, entry.Source).Should().Be((150m, EntrySource.Recent));

        await phone.GoAsync($"/food/add?date={Today}&meal=Dinner&tab=text");
        await phone.Page.Locator("#text").PressSequentiallyAsync("cottage cheese, a banana");
        await phone.Page.WaitForTimeoutAsync(600);
        (await phone.Page.Locator("#type-suggestions form").CountAsync()).Should().Be(0, "a list goes to the parser");
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task Typed_words_propose_the_food_confirmed_for_them_last_time()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        await phone.GoAsync($"/food/add?date={Today}&meal=Lunch&tab=text");
        await phone.Page.Locator("textarea[name=text], input[name=text]").First.FillAsync("200 g cottage cheese");
        await phone.NavigateByAsync(() => phone.Page.Locator("form[action='/food/parse'] button[type=submit]").First.TapAsync());
        var matched = await phone.Page.Locator(".result").First.Locator("textarea[name$='Description']").InputValueAsync();
        await phone.NavigateByAsync(() => phone.Page.Locator("form[action='/food/confirm'] button[type=submit]").Last.TapAsync());

        await phone.GoAsync($"/food/add?date={Today}&meal=Dinner&tab=text");
        await phone.Page.Locator("textarea[name=text], input[name=text]").First.FillAsync("cottage cheese");
        await phone.NavigateByAsync(() => phone.Page.Locator("form[action='/food/parse'] button[type=submit]").First.TapAsync());

        var row = phone.Page.Locator(".result").First;
        (await row.Locator("[data-chip]").TextContentAsync())!.Trim().Should().Be("Your usual");
        (await row.Locator("input[name$='Grams']").InputValueAsync()).Should().Be("200");
        (await row.Locator("[data-note]").AllTextContentsAsync()).Should().Contain("Your usual amount, 200 g");
        (await row.Locator("textarea[name$='Description']").InputValueAsync()).Should().Be(matched);
        phone.ShouldHaveNoErrors();
    }

    [Theory]
    [InlineData(E2EFixture.Chromium, 320)]
    public async Task Phase_16_text_fits_in_Bulgarian(string browser, int width)
    {
        var (code, _) = await ProductAsync();
        await using var phone = await app.SignedInPhoneAsync(browser, width);
        await phone.WithTargetsAsync(app, bulgarian: true);
        var shots = Environment.GetEnvironmentVariable("PHASE16_SHOTS");

        async Task NoSidewaysScrollAsync(string where)
        {
            var wide = await phone.Page.EvaluateAsync<string[]>("""
                () => document.documentElement.scrollWidth <= window.innerWidth ? [] :
                    [`page ${document.documentElement.scrollWidth} > ${window.innerWidth}`, ...[...document.querySelectorAll("body *")]
                        .filter((e) => e.getBoundingClientRect().right > window.innerWidth + 0.5 || e.scrollWidth > e.clientWidth + 1)
                        .map((e) => `${e.tagName}.${e.className} right=${e.getBoundingClientRect().right} sw=${e.scrollWidth} cw=${e.clientWidth} "${e.textContent.trim().slice(0, 30)}"`)]
                """);
            wide.Should().BeEmpty($"{where} has no horizontal page scroll");
        }

        async Task ShotAsync(string name)
        {
            if (!string.IsNullOrEmpty(shots))
            {
                await phone.Page.ScreenshotAsync(new() { Path = Path.Combine(shots, $"{name}-{browser}-{width}.png"), FullPage = true });
            }
        }

        await phone.PostAsync("/food/log-item", new() { ["date"] = Today, ["meal"] = "Lunch", ["foodItemId"] = FoodId(code), ["grams"] = "250", ["source"] = "Barcode" });
        await phone.GoAsync($"/food/barcode?date={Today}&meal=Lunch&code={code}");
        (await phone.Page.Locator("[data-last-time]").TextContentAsync())!.Trim().Should().Be("Последно");
        var another = phone.Page.Locator("button[name=next][value=scan]");
        (await another.TextContentAsync())!.Trim().Should().Be("Добави и сканирай още");
        var box = await Phone.BoxAsync(another);
        box.Height.Should().BeGreaterThanOrEqualTo(44);
        box.X.Should().BeGreaterThanOrEqualTo(0);
        (box.X + box.Width).Should().BeLessThanOrEqualTo(width);
        await ShotAsync("barcode");
        await NoSidewaysScrollAsync("the barcode result");

        await phone.GoAsync($"/food/add?date={Today}&meal=Lunch&tab=text");
        await phone.Page.Locator("textarea[name=text], input[name=text]").First.FillAsync("200 g cottage cheese");
        await phone.NavigateByAsync(() => phone.Page.Locator("form[action='/food/parse'] button[type=submit]").First.TapAsync());
        await phone.NavigateByAsync(() => phone.Page.Locator("form[action='/food/confirm'] button[type=submit]").Last.TapAsync());

        await phone.GoAsync($"/food/add?date={Today}&meal=Dinner&tab=text");
        await phone.Page.Locator("textarea[name=text], input[name=text]").First.FillAsync("cottage cheese");
        await phone.NavigateByAsync(() => phone.Page.Locator("form[action='/food/parse'] button[type=submit]").First.TapAsync());
        var row = phone.Page.Locator(".result").First;
        var chip = row.Locator("[data-chip]");
        (await chip.TextContentAsync())!.Trim().Should().Be("Обичайно");
        (await row.Locator("[data-note]").AllTextContentsAsync()).Should().Contain("Обичайното ти количество, 200 г");
        var chipBox = await Phone.BoxAsync(chip);
        var rowBox = await Phone.BoxAsync(row);
        (chipBox.X + chipBox.Width).Should().BeLessThanOrEqualTo(Math.Min(width, rowBox.X + rowBox.Width + 1));
        await ShotAsync("confirm");
        await NoSidewaysScrollAsync("the confirmation list");
        phone.ShouldHaveNoErrors();
    }

    private string FoodId(string code)
    {
        using var db = app.Db.CreateContext(null);
        return db.FoodItems.Single(f => f.Barcode == code).Id.ToString();
    }

    [Fact]
    public async Task A_meal_is_saved_logged_again_and_deleted()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        await phone.GoAsync("/food");
        await phone.PostAsync("/food/quick", new() { ["date"] = Today, ["meal"] = "Lunch", ["description"] = "Wrap", ["kcal"] = "600", ["protein"] = "40" });
        await phone.GoAsync("/food");

        // Save lunch as a meal from the meal's add sheet.
        await phone.Page.Locator("#meal-lunch .fd-add").TapAsync();
        await phone.Page.Locator("#add-sheet-lunch .fd-sheet-row", new() { HasText = "Save as a meal" }).TapAsync();
        await phone.Page.FillAsync("#meal-name", "Usual lunch");
        await phone.NavigateByAsync(() => phone.Page.Locator("#food-sheet-body button[type=submit]").TapAsync());
        (await phone.Page.Locator(".toast, .banner").AllInnerTextsAsync()).Should().Contain(t => t.Contains("Saved as a meal."));

        // Log it to dinner from Recent.
        await phone.GoAsync($"/food/add?date={Today}&meal=Dinner&tab=recent");
        await phone.Page.Locator("button.row-link", new() { HasText = "Usual lunch" }).TapAsync();
        await phone.Page.Locator("#food-sheet-body form[action$='/log'] button[type=submit]").WaitForAsync();
        await phone.NavigateByAsync(() => phone.Page.Locator("#food-sheet-body form[action$='/log'] button[type=submit]").TapAsync());
        (await phone.Page.Locator("#meal-dinner").InnerTextAsync()).Should().Contain("Wrap");

        // Delete it, through the confirmation sheet.
        await phone.GoAsync($"/food/add?date={Today}&meal=Dinner&tab=recent");
        await phone.Page.Locator("button.row-link", new() { HasText = "Usual lunch" }).TapAsync();
        await phone.Page.Locator("#food-sheet-body form[action$='/delete'] button[type=submit]").TapAsync();
        await phone.NavigateByAsync(() => phone.Page.Locator("#confirm-sheet [data-confirm-yes]").TapAsync());
        (await phone.Page.Locator("button.row-link", new() { HasText = "Usual lunch" }).CountAsync()).Should().Be(0);

        await using var db = app.Db.CreateContext(await app.UserIdAsync(phone));
        (await db.SavedMeals.CountAsync()).Should().Be(0);
        phone.ShouldHaveNoErrors();
    }
}
