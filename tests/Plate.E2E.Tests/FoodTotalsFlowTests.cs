using System.Globalization;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Plate.Core.Domain;
using Plate.Core.Time;

namespace Plate.E2E.Tests;

/// <summary>"Food suggestions", the sheets behind the day's totals and the protein sort, on a phone (SPEC 7 Food).</summary>
public class FoodTotalsFlowTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    private static readonly DateOnly Today = UserClock.Today(DateTimeOffset.UtcNow, UserProfile.DefaultTimeZoneId);

    private async Task SeedAsync(Phone phone)
    {
        var id = await app.UserIdAsync(phone);
        await using var db = app.Db.CreateContext(id);
        FoodLogEntry Entry(int daysAgo, Meal meal, string name, decimal grams, decimal kcal, decimal protein, decimal fat, decimal? fiber) => new()
        {
            UserId = id, Date = Today.AddDays(-daysAgo), Meal = meal, Description = name, Grams = grams, Kcal = kcal, ProteinG = protein, CarbsG = 20, FatG = fat,
            FiberG = fiber, SaturatedFatG = fat / 3, CreatedAt = DateTimeOffset.UtcNow.AddDays(-daysAgo),
        };
        db.FoodLog.AddRange(
            Entry(0, Meal.Breakfast, "Овесени ядки с прясно мляко и мед", 250, 380, 14, 7, 6), Entry(0, Meal.Lunch, "Мусака с кисело мляко", 400, 620, 31, 36, null),
            Entry(0, Meal.Lunch, "Шопска салата", 300, 210, 8, 16, 4), Entry(0, Meal.Snack, "Ябълка", 180, 94, 0.5m, 0.3m, 4),
            Entry(1, Meal.Dinner, "Пилешко филе на скара", 200, 330, 62, 7, 0), Entry(1, Meal.Snack, "Извара", 150, 165, 25, 6, 0),
            Entry(2, Meal.Snack, "Скир", 150, 95, 16, 0.3m, 0), Entry(2, Meal.Breakfast, "Банан", 120, 107, 1.3m, 0.4m, 3), Entry(3, Meal.Snack, "Бадеми", 30, 174, 6, 15, 4));
        await db.SaveChangesAsync();
    }

    [Theory]
    [MemberData(nameof(PhoneLayouts.Cases), MemberType = typeof(PhoneLayouts))]
    public async Task Adding_what_fits_logs_it_into_this_meal_and_Undo_takes_it_back(string browser, int width, bool bulgarian, Theme theme)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, width: width);
        await phone.SetLayoutAsync(app, bulgarian, theme);
        await SeedAsync(phone);
        await using var db = app.Db.CreateContext(await app.UserIdAsync(phone));
        var page = phone.Page;
        await phone.GoAsync("/food");

        var card = page.Locator(".fd-fits");
        (await card.Locator("summary .fd-meta").InnerTextAsync()).Should().StartWith("Пилешко филе на скара · Извара · Скир", "the names already answer the question");
        (await card.Locator("form").First.IsVisibleAsync()).Should().BeFalse("the card is folded, so the meals stay where they are");
        var gaps = await page.EvaluateAsync<double[]>(
            "() => { const r = s => document.querySelector(s).getBoundingClientRect(); return [r('.fd-fits').top - r('.fd-summary').bottom, r('.fd-meals').top - r('.fd-fits').bottom]; }");
        gaps[0].Should().BeApproximately(gaps[1], 1, "it belongs neither to the totals nor to the meals");
        await card.Locator("summary").TapAsync();
        (await card.Locator("summary .fd-meta").InnerTextAsync()).Should().NotContain("Извара", "the rows name the foods now").And.Contain(bulgarian ? "ккал" : "kcal");
        (await card.Locator("form").CountAsync()).Should().Be(4);
        var first = card.Locator("form").First;
        (await first.Locator("button").EvaluateAsync<bool>("e => { const r = e.getBoundingClientRect(); return r.width >= 44 && r.height >= 36; }")).Should().BeTrue();
        (await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth")).Should().BeTrue();
        var meal = Enum.Parse<Meal>(await first.Locator("[name=meal]").InputValueAsync());

        await phone.NavigateByAsync(() => first.Locator("button").TapAsync());

        var toast = page.Locator("#toast button");
        await toast.WaitForAsync();
        var added = await db.FoodLog.AsNoTracking().OrderByDescending(e => e.Id).FirstAsync();
        (added.Description, added.Meal, added.Date, added.Grams).Should().Be(("Пилешко филе на скара", meal, Today, 200m));
        (await page.Locator($"#meal-{meal.ToString().ToLowerInvariant()}").InnerTextAsync()).Should().Contain("Пилешко филе на скара");
        (await card.Locator("summary .fd-meta").InnerTextAsync()).Should().NotContain("Пилешко филе на скара", "it was eaten today now");

        await phone.NavigateByAsync(() => toast.TapAsync());
        await page.WaitForFunctionAsync("() => document.querySelector('.fd-fits summary')?.textContent.includes('Пилешко филе на скара')");
        (await db.FoodLog.CountAsync(e => e.Date == Today)).Should().Be(4);
        phone.ShouldHaveNoErrors();
    }

    [Theory]
    [MemberData(nameof(PhoneLayouts.Cases), MemberType = typeof(PhoneLayouts))]
    public async Task Tapping_a_total_lists_what_it_is_made_of_also_offline(string browser, int width, bool bulgarian, Theme theme)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, width: width);
        await phone.SetLayoutAsync(app, bulgarian, theme);
        await SeedAsync(phone);
        var page = phone.Page;
        await phone.GoAsync("/food");
        foreach (var total in await page.Locator(".fd-open").AllAsync())
        {
            (await total.EvaluateAsync<double>("e => e.getBoundingClientRect().height")).Should().BeGreaterThanOrEqualTo(44);
        }

        // The ? inside the fiber row still explains; it doesn't open the row.
        await page.Locator(".fd-opens .info-btn").TapAsync();
        await page.Locator(".fd-opens .info-popover.is-open").WaitForAsync();
        (await page.Locator("#made-of-fiber").IsVisibleAsync()).Should().BeFalse();
        await phone.AnimationsDoneAsync(".fd-opens .info-popover");
        (await page.Locator(".fd-opens .info-popover").EvaluateAsync<bool>(
            "p => { const r = p.getBoundingClientRect(); return [0.1, 0.3, 0.5, 0.7, 0.9].every(y => [0.1, 0.5, 0.9].every(x => p.contains(document.elementFromPoint(r.left + r.width * x, r.top + r.height * y)))); }"))
            .Should().BeTrue("the rows under the explanation stay under it");
        await page.Keyboard.PressAsync("Escape");
        await page.Locator(".fd-opens .info-popover").WaitForAsync(new() { State = Microsoft.Playwright.WaitForSelectorState.Hidden });

        await phone.Context.SetOfflineAsync(true);
        var fat = page.Locator("#made-of-fat");
        // On the value, not the button under it: the whole row opens the sheet.
        var value = page.Locator(".fd-opens:has([data-sheet-open=made-of-fat]) .fd-value");
        await value.EvaluateAsync("e => e.scrollIntoView({ block: 'center', behavior: 'instant' })");
        (await value.EvaluateAsync<bool>("e => { const r = e.getBoundingClientRect(); return document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2).matches('[data-sheet-open=made-of-fat]'); }")).Should().BeTrue();
        await value.TapAsync(new() { Force = true });
        await phone.AnimationsDoneAsync("#made-of-fat .sheet-panel");
        (await fat.Locator(".fd-entry-name").AllInnerTextsAsync()).Should().Equal("Мусака с кисело мляко", "Шопска салата", "Овесени ядки с прясно мляко и мед", "Ябълка");
        (await fat.Locator(".fd-part-value").First.InnerTextAsync()).Should().Contain("36").And.Contain("61%");
        (await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth")).Should().BeTrue();
        await fat.Locator("[data-sheet-close]").TapAsync();
        await fat.WaitForAsync(new() { State = Microsoft.Playwright.WaitForSelectorState.Hidden });
        await page.Locator("[data-sheet-open=made-of-fiber]").FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        var fiber = page.Locator("#made-of-fiber");
        await phone.AnimationsDoneAsync("#made-of-fiber .sheet-panel");
        (await fiber.Locator(".fd-part").Last.InnerTextAsync()).Should().Contain("Мусака").And.Contain(bulgarian ? "няма стойност" : "no value");
        await phone.Context.SetOfflineAsync(false);

        await phone.NavigateByAsync(() => fiber.Locator(".fd-part").First.TapAsync());
        new Uri(page.Url).AbsolutePath.Should().StartWith("/food/entries/");
        await page.EvaluateAsync("history.back()");
        await page.Locator(".fd-summary").WaitForAsync();
        (await fiber.IsVisibleAsync()).Should().BeFalse("Back leads to the day, not into the sheet");
    }

    [Theory]
    [InlineData("webkit", 320)]
    [InlineData("chromium", 390)]
    public async Task Search_can_sort_by_protein_and_keeps_it_in_the_address(string browser, int width)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, width: width);
        await phone.SetLayoutAsync(app, true, Theme.Dark);
        var page = phone.Page;
        await phone.GoAsync("/food/add?meal=Lunch&tab=search&q=сирене");
        var byName = await page.Locator("#search-results [data-name]").First.GetAttributeAsync("data-name");

        await page.RunAndWaitForResponseAsync(() => page.Locator("select[name=sort]").SelectOptionAsync("protein"), r => r.Url.Contains("sort=protein"));
        await page.WaitForFunctionAsync("name => document.querySelector('#search-results [data-name]').dataset.name !== name", byName);

        page.Url.Should().Contain("sort=protein");
        var ratios = await page.Locator("#search-results [data-per100]").EvaluateAllAsync<double[]>("rows => rows.map(r => r.dataset.per100.split(',').map(Number)).map(([kcal, protein]) => protein / kcal)");
        ratios.Should().HaveCountGreaterThan(5).And.BeInDescendingOrder();
        await page.ReloadAsync();
        (await page.Locator("select[name=sort]").InputValueAsync()).Should().Be("protein");
        (await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth")).Should().BeTrue();
        phone.ShouldHaveNoErrors();
    }
}
