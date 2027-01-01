using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;
using Plate.Core.Domain;
using Plate.Core.Time;

namespace Plate.E2E.Tests;

/// <summary>Food search shows results as you type (SPEC 7 Food, Phase 11).</summary>
public class FoodSearchTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task The_meal_shortcut_and_search_tab_accept_typing_during_the_tap(string browser)
    {
        await using var phone = await app.SignedInPhoneAsync(browser);
        await phone.GoAsync("/food");
        await phone.TapAsync("#meal-breakfast .fd-add");

        // Mobile Safari needs a field focused inside the tap, before the next page has arrived.
        await phone.Page.EvaluateAsync("""
            () => window.addEventListener("click", event => {
                if (event.target.closest("a[href*='tab=search']") && document.activeElement.matches("input[type=search]")) {
                    document.execCommand("insertText", false, "banana");
                }
            })
            """);
        foreach (var source in new[] { "#add-sheet-breakfast", ".mode-tabs" })
        {
            if (source == ".mode-tabs")
            {
                await phone.NavigateByAsync(() => phone.TapAsync(".mode-tabs a[href*='tab=text']"));
            }

            await phone.NavigateByAsync(() => phone.TapAsync($"{source} a[href*='tab=search']"));
            var query = phone.Page.Locator(".fa-search input[name=q]");
            (await query.InputValueAsync()).Should().Be("banana");
            (await query.EvaluateAsync<bool>("el => el === document.activeElement")).Should().BeTrue();
            await phone.Page.Locator("#search-results .row-title").First.WaitForAsync();
            phone.Page.Url.Should().Contain("meal=Breakfast").And.Contain("q=banana");
        }

        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task Typing_shows_results_without_pressing_enter()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        await phone.GoAsync("/food/add?meal=Lunch&tab=search");
        await phone.Page.Locator("input[name=q]").PressSequentiallyAsync("banana", new() { Delay = 40 });

        var first = phone.Page.Locator("#search-results .row-title").First;
        await first.WaitForAsync(new() { Timeout = 5000 });
        (await first.TextContentAsync())!.Trim().Should().Be("Bananas, raw");
        phone.Page.Url.Should().Contain("q=banana", "the address follows, so Back returns to the same results");
        phone.ShouldHaveNoErrors();
    }

    private static string Today => UserClock.Today(DateTimeOffset.UtcNow, UserProfile.DefaultTimeZoneId).ToString("yyyy-MM-dd");

    private static ILocator Result(Phone phone, string name) =>
        phone.Page.Locator("#search-results form.portion").Filter(new() { Has = phone.Page.GetByText(name, new() { Exact = true }) }).First;

    private static ILocator Picked(Phone phone, string name) => phone.Page.Locator("[data-picks-list] [data-pick]", new() { HasText = name });

    private async Task<List<FoodLogEntry>> LoggedAsync(string email)
    {
        await using var db = app.Db.CreateContext(null);
        var userId = await db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync();
        return await db.FoodLog.IgnoreQueryFilters().Where(e => e.UserId == userId).OrderBy(e => e.Id).ToListAsync();
    }

    /// <summary>Three foods named so that one search finds two of them and another the third.</summary>
    private async Task<(string Tag, string Soup, string Bread, string Product, string Code)> FoodsAsync()
    {
        var tag = "Zq" + Guid.NewGuid().ToString("N")[..6];
        var code = BarcodeFieldTests.NewEan();
        await using var db = app.Db.CreateContext(null);
        FoodItem Food(string name, decimal kcal, string? barcode = null) => new()
        {
            Name = name, Barcode = barcode, KcalPer100g = kcal, ProteinPer100g = 10, CarbsPer100g = 5, FatPer100g = 2, Source = FoodSource.OpenFoodFacts,
        };
        db.FoodItems.AddRange(Food($"{tag} soup", 50), Food($"{tag} bread", 250), Food($"Wafer {tag}", 400, code));
        await db.SaveChangesAsync();
        return (tag, $"{tag} soup", $"{tag} bread", $"Wafer {tag}", code);
    }

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task Foods_picked_from_different_searches_are_saved_together(string browser)
    {
        var (tag, soup, bread, product, code) = await FoodsAsync();
        await using var phone = await app.SignedInPhoneAsync(browser);
        await phone.GoAsync($"/food/add?date={Today}&meal=Lunch&tab=search&q={tag}");
        var bar = phone.Page.Locator("[data-picks-bar]");
        (await bar.IsVisibleAsync()).Should().BeFalse("nothing is picked yet");

        // The list appears above the results, and the result tapped stays where it was.
        await Result(phone, soup).Locator("input[name=grams]").FillAsync("300");
        var toggle = Result(phone, soup).Locator("[data-pick-toggle]");
        await toggle.TapAsync();
        await Picked(phone, soup).WaitForAsync();
        (await toggle.GetAttributeAsync("aria-pressed")).Should().Be("true");
        (await bar.Locator("[data-review-count]").TextContentAsync()).Should().Be("1 food");
        (await bar.Locator("[data-review-kcal]").TextContentAsync()).Should().Be("150 kcal");
        (await LoggedAsync(phone.Email)).Should().BeEmpty("Add only picks");

        // Out again with a second tap, and in with Enter in the amount; Enter again doesn't take it out.
        await toggle.TapAsync();
        await Picked(phone, soup).WaitForAsync(new() { State = WaitForSelectorState.Detached });
        (await bar.IsVisibleAsync()).Should().BeFalse();
        await Result(phone, soup).Locator("input[name=grams]").PressAsync("Enter");
        await Picked(phone, soup).WaitForAsync();
        await Result(phone, soup).Locator("input[name=grams]").PressAsync("Enter");
        (await Picked(phone, soup).CountAsync()).Should().Be(1);
        await Result(phone, bread).Locator("[data-pick-toggle]").TapAsync();
        await Picked(phone, bread).WaitForAsync();

        // Another search keeps the picks, and a product's own page adds to them.
        var search = phone.Page.Locator("input[name=q]");
        await phone.Page.RunAndWaitForResponseAsync(() => search.FillAsync(product), r => r.Url.Contains("q=Wafer"));
        await Result(phone, product).WaitForAsync();
        (await phone.Page.Locator("[data-pick]").CountAsync()).Should().Be(2);
        await phone.GoAsync($"/food/barcode?date={Today}&meal=Lunch&code={code}&from=search&q={tag}");
        await phone.Page.Locator("#grams").FillAsync("40");
        var add = phone.Page.Locator("form[action='/food/log-item'] button[type=submit]");
        (await add.TextContentAsync()).Should().Be("Add", "it picks the product; Save to lunch logs it");
        await phone.NavigateByAsync(() => add.TapAsync(), "/food/add");
        phone.Page.Url.Should().Contain("tab=search");
        (await phone.Page.Locator("[data-pick]").CountAsync()).Should().Be(3);

        // The amount is the same one in the list and on the result.
        await Picked(phone, bread).Locator("[data-field=Grams]").FillAsync("60");
        (await Result(phone, bread).Locator("input[name=grams]").InputValueAsync()).Should().Be("60");
        (await Picked(phone, bread).Locator("[data-totals]").TextContentAsync()).Should().Contain("150 kcal");
        (await bar.Locator("[data-review-count]").TextContentAsync()).Should().Be("3 foods");
        (await bar.Locator("[data-review-kcal]").TextContentAsync()).Should().Be("460 kcal");

        await phone.NavigateByAsync(() => bar.Locator("button[type=submit]").TapAsync(), "/food");
        (await LoggedAsync(phone.Email)).Select(e => (e.Description, e.Grams, e.Meal, e.Source)).Should().Equal(
            (soup, 300m, Meal.Lunch, EntrySource.Search), (bread, 60m, Meal.Lunch, EntrySource.Search), (product, 40m, Meal.Lunch, EntrySource.Barcode));

        await phone.GoAsync($"/food/add?date={Today}&meal=Lunch&tab=search&q={tag}");
        (await phone.Page.Locator("[data-pick]").CountAsync()).Should().Be(0, "saved foods are no longer picked");
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task Picks_left_unsaved_are_mentioned_once_and_stay_with_their_meal()
    {
        var (tag, soup, bread, _, _) = await FoodsAsync();
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        await phone.GoAsync($"/food/add?date={Today}&meal=Lunch&tab=search&q={tag}");
        await Result(phone, soup).Locator("[data-pick-toggle]").TapAsync();
        await Result(phone, bread).Locator("[data-pick-toggle]").TapAsync();
        await Picked(phone, bread).WaitForAsync();

        await phone.GoAsync("/food");
        var notice = phone.Page.GetByText("The foods you selected in Search aren't saved yet.");
        await notice.WaitForAsync();
        await phone.GoAsync("/food");
        (await notice.CountAsync()).Should().Be(0);

        await phone.GoAsync($"/food/add?date={Today}&meal=Dinner&tab=search&q={tag}");
        (await phone.Page.Locator("[data-pick]").CountAsync()).Should().Be(0, "they were picked for lunch");
        await phone.GoAsync($"/food/add?date={Today}&meal=Lunch&tab=search&q={tag}");
        (await phone.Page.Locator("[data-pick]").CountAsync()).Should().Be(2);
        await phone.Page.GetByRole(AriaRole.Button, new() { Name = $"Remove {soup}" }).TapAsync();
        (await phone.Page.Locator("[data-pick]").AllInnerTextsAsync()).Should().ContainSingle().Which.Should().Contain(bread);
        (await Result(phone, soup).Locator("[data-pick-toggle]").GetAttributeAsync("aria-pressed")).Should().Be("false");
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task Picking_a_result_further_down_does_not_move_it()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        await phone.GoAsync($"/food/add?date={Today}&meal=Lunch&tab=search&q=banana");
        var toggle = phone.Page.Locator("#search-results [data-pick-toggle]").Nth(4);
        await toggle.ScrollIntoViewIfNeededAsync();
        await phone.Page.EvaluateAsync("() => window.scrollBy(0, 150)");
        var before = (await Phone.BoxAsync(toggle)).Y;
        await toggle.TapAsync();
        await phone.Page.Locator("[data-pick]").WaitForAsync();
        (await Phone.BoxAsync(toggle)).Y.Should().BeApproximately(before, 2);
    }

    [Fact]
    public async Task A_food_deleted_in_settings_leaves_the_picks_and_one_deleted_elsewhere_is_named()
    {
        var tag = "Zq" + Guid.NewGuid().ToString("N")[..6];
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        var userId = await app.UserIdAsync(phone);
        FoodItem Own(string name) => new()
        {
            Name = $"{tag} {name}", OwnerUserId = userId, AddedByUserId = userId, Source = FoodSource.Manual, KcalPer100g = 50, ProteinPer100g = 5, CarbsPer100g = 5, FatPer100g = 1,
        };
        var (soup, bread, salad) = (Own("soup"), Own("bread"), Own("salad"));
        await using var db = app.Db.CreateContext(userId);
        db.FoodItems.AddRange(soup, bread, salad);
        await db.SaveChangesAsync();
        var search = $"/food/add?meal=Lunch&tab=search&q={tag}&date={Today}";
        await phone.GoAsync(search);
        foreach (var food in new[] { soup, bread, salad })
        {
            await Result(phone, food.Name).Locator("[data-pick-toggle]").TapAsync();
        }

        await phone.GoAsync($"/settings/foods/{soup.Id}");
        await phone.Page.Locator("form[action$='/delete'] button").TapAsync();
        await phone.NavigateByAsync(() => phone.Page.Locator("#confirm-sheet [data-confirm-yes]").TapAsync(), "/settings/foods");
        await phone.GoAsync(search);
        (await phone.Page.Locator("[data-picks-list] [data-pick-name]").AllTextContentsAsync()).Should().Equal(bread.Name, salad.Name);

        db.FoodItems.Remove(bread);
        await db.SaveChangesAsync();
        await phone.Page.Locator(".review-save").TapAsync();
        await Assertions.Expect(phone.Page.Locator(".toast")).ToContainTextAsync($"{bread.Name} was deleted");
        (await LoggedAsync(phone.Email)).Should().BeEmpty();

        await Picked(phone, bread.Name).Locator("[data-unpick]").TapAsync();
        await phone.NavigateByAsync(() => phone.Page.Locator(".review-save").TapAsync(), "/food");
        (await LoggedAsync(phone.Email)).Should().ContainSingle().Which.Description.Should().Be(salad.Name);
    }

    [Fact]
    public async Task Results_for_an_earlier_search_that_arrive_late_do_not_replace_the_ones_of_the_chosen_category()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        await phone.GoAsync("/food/add?meal=Lunch&tab=search");
        var (held, release) = (new TaskCompletionSource(), new TaskCompletionSource());
        await phone.Page.RouteAsync(url => url.Contains("q=banana") && !url.Contains("category=Fruit"), async route =>
        {
            held.TrySetResult();
            await release.Task;
            try
            {
                await route.ContinueAsync();
            }
            catch (PlaywrightException)
            {
                // The page gave the request up, as it should.
            }
        });

        await phone.Page.Locator("input[name=q]").FillAsync("banana");
        await held.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await phone.Page.RunAndWaitForResponseAsync(() => phone.Page.Locator("select[name=category]").SelectOptionAsync("Fruit"), r => r.Url.Contains("category=Fruit"));
        await phone.Page.Locator("#search-results .row-title").First.WaitForAsync();
        release.SetResult();
        await phone.Page.EvaluateAsync("() => new Promise(done => setTimeout(done, 1000))");

        phone.Page.Url.Should().Contain("category=Fruit");
        var titles = await phone.Page.Locator("#search-results .row-title").AllInnerTextsAsync();
        titles.Should().Contain("Bananas, raw").And.NotContain(t => t.Contains("bread", StringComparison.OrdinalIgnoreCase) || t.Contains("Babyfood"));
    }
}
