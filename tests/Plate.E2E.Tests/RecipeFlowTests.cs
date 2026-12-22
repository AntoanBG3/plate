using FluentAssertions;
using Plate.Core.Domain;
using Plate.Core.Time;

namespace Plate.E2E.Tests;

/// <summary>Phase 18: a recipe built in the editor, then logged from Recent and by typing its name (SPEC 5.12, 7 Food).</summary>
public class RecipeFlowTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    private static string Today => UserClock.Today(DateTimeOffset.UtcNow, UserProfile.DefaultTimeZoneId).ToString("yyyy-MM-dd");

    [Theory]
    [InlineData(E2EFixture.Chromium, true)]
    public async Task A_recipe_is_built_from_typed_and_found_ingredients_and_logged_by_weight(string browser, bool bulgarian)
    {
        await using var phone = await app.SignedInPhoneAsync(browser);
        await phone.WithTargetsAsync(app, bulgarian);
        string T(string en, string bg) => bulgarian ? bg : en;
        var name = "Lentil stew " + Guid.NewGuid().ToString("N")[..4];

        await phone.GoAsync($"/food/add?date={Today}&meal=Dinner&tab=recent");
        await phone.NavigateByAsync(() => phone.Page.Locator("a[href^='/food/recipes/new']").TapAsync());
        await phone.Page.Locator("#r-name").FillAsync(name);

        (await phone.Page.Locator("[data-review-save]").IsDisabledAsync()).Should().BeTrue("a recipe needs an ingredient");

        // Typed ingredients become Check foods cards.
        await phone.Page.Locator("#r-text").FillAsync("300 g lentils, 200 g carrots");
        await phone.Page.RunAndWaitForResponseAsync(() => phone.Page.Locator("[data-recipe-parse]").TapAsync(), r => r.Url.Contains("/food/recipes/parse"));
        var rows = phone.Page.Locator("#recipe-rows .result");
        await rows.Nth(1).WaitForAsync();
        (await rows.CountAsync()).Should().Be(2);
        (await phone.Page.Locator("#r-text").InputValueAsync()).Should().BeEmpty("the typed words are now rows");

        // A food found by search is added at its serving or 100 g; the search clears.
        await phone.Page.Locator("[data-module=recipe-editor] input[name=q]").FillAsync("olive oil");
        var result = phone.Page.Locator("#recipe-search-results [data-recipe-add]").First;
        await result.WaitForAsync();
        await phone.Page.RunAndWaitForResponseAsync(() => result.TapAsync(), r => r.Url.Contains("/food/recipes/ingredient"));
        await rows.Nth(2).WaitForAsync();
        (await phone.Page.Locator("#recipe-search-results [data-recipe-add]").CountAsync()).Should().Be(0);
        await rows.Nth(2).Locator("input[name$='.Grams']").FillAsync("20");

        await phone.Page.Locator("#r-yield").FillAsync("1200");
        var kcalPer100 = int.Parse((await phone.Page.Locator("[data-dish=kcal]").TextContentAsync())!);
        kcalPer100.Should().BePositive();
        (await phone.Page.Locator("[data-review-count]").TextContentAsync()).Should().Be(T("3 ingredients", "3 съставки"));
        (await phone.Page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= window.innerWidth")).Should().BeTrue("nothing scrolls sideways at 390 px");

        await phone.NavigateByAsync(() => phone.Page.Locator("button[type=submit]", new() { HasText = T("Save recipe", "Запази рецептата") }).TapAsync());
        new Uri(phone.Page.Url).Query.Should().Contain("tab=recent");
        var recipe = phone.Page.Locator("[data-recipes] form.portion", new() { HasText = name });
        (await recipe.TextContentAsync()).Should().Contain(T("3 ingredients", "3 съставки"));
        // The Bulgarian text keeps the number and unit together with a non-breaking space; the row defaults to 300 g.
        (await recipe.TextContentAsync()).Should().MatchRegex($@"\b{kcalPer100 * 3}\s{T("kcal", "ккал")}", "the saved values are those previewed");

        // Logged from Recent by weight.
        await recipe.Locator("input[name=grams]").FillAsync("350");
        await phone.NavigateByAsync(() => recipe.Locator("button[type=submit]").TapAsync());
        new Uri(phone.Page.Url).AbsolutePath.Should().Be("/food");
        (await phone.Page.Locator("main").InnerTextAsync()).Should().Contain(name).And.Contain("350");

        // And it is the account's own food when typed.
        await phone.GoAsync($"/food/add?date={Today}&meal=Dinner&tab=text");
        await phone.Page.Locator("textarea[name=text], input[name=text]").First.FillAsync($"350 g {name.ToLowerInvariant()}");
        await phone.NavigateByAsync(() => phone.Page.Locator("form[action='/food/parse'] button[type=submit]").First.TapAsync());
        (await phone.Page.Locator(".result [data-using]").First.TextContentAsync()).Should().Contain(name);
        (await phone.Page.Locator(".result [data-state-choice]").CountAsync()).Should().Be(0);

        // Opened again, it has its cards and values; Delete asks first.
        await phone.GoAsync($"/food/add?date={Today}&meal=Dinner&tab=recent");
        await phone.NavigateByAsync(() => recipe.Locator("a[href^='/food/recipes/']").TapAsync());
        (await rows.CountAsync()).Should().Be(3);
        (await phone.Page.Locator("[data-dish=kcal]").TextContentAsync()).Should().Be(kcalPer100.ToString());
        await phone.Page.Locator("button[form=recipe-delete]").TapAsync();
        await phone.NavigateByAsync(() => phone.Page.Locator("#confirm-sheet [data-confirm-yes]").TapAsync());
        new Uri(phone.Page.Url).Query.Should().Contain("tab=recent");
        (await recipe.CountAsync()).Should().Be(0);
        phone.ShouldHaveNoErrors();
    }

    /// <summary>An ingredient works as a card on Check foods does: the stepper, leaving it out, another food.</summary>
    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task An_ingredient_card_steps_its_amount_is_left_out_and_changes_food(string browser)
    {
        await using var phone = await app.SignedInPhoneAsync(browser);
        await phone.GoAsync($"/food/recipes/new?date={Today}&meal=Dinner");
        await phone.Page.Locator("#r-text").FillAsync("300 g lentils, 200 g carrots");
        await phone.Page.Locator("[data-recipe-parse]").TapAsync();
        var cards = phone.Page.Locator("#recipe-rows [data-card]");
        await cards.Nth(1).WaitForAsync();
        var lentils = cards.First;
        var kcal = phone.Page.Locator("[data-review-kcal]");
        var before = await kcal.TextContentAsync();

        await lentils.Locator("[data-qty-step='1']").TapAsync();
        (await lentils.Locator("input[name$='.Grams']").InputValueAsync()).Should().Be("310");
        (await kcal.TextContentAsync()).Should().NotBe(before, "the bar follows the amounts");

        await lentils.Locator(".card-check-input").UncheckAsync();
        (await phone.Page.Locator("[data-review-count]").TextContentAsync()).Should().Be("1 ingredient");
        await lentils.Locator(".card-check-input").CheckAsync();
        (await phone.Page.Locator("[data-review-count]").TextContentAsync()).Should().Be("2 ingredients");

        // A food counted in ml shows ml on Check foods, but a recipe is weighed: the card keeps g. A database food's values are fixed.
        await lentils.Locator("[data-change-food]").TapAsync();
        await phone.Page.Locator("[data-change-search]").FillAsync("olive oil");
        var pick = phone.Page.Locator("#change-food-results [data-candidate]", new() { HasText = "Oil, olive" }).First;
        await pick.WaitForAsync();
        await pick.EvaluateAsync("b => { b.dataset.unit = 'ml'; }");
        await pick.TapAsync();
        (await lentils.Locator("[name$='.Description']").InputValueAsync()).Should().StartWith("Oil, olive");
        (await lentils.GetAttributeAsync("class")).Should().NotContain("in-millilitres");
        (await lentils.Locator("[data-state-choice]").CountAsync()).Should().Be(0);
        (await lentils.Locator("input[name$='.Kcal']").GetAttributeAsync("readonly")).Should().NotBeNull();
        (await lentils.Locator("[data-macro=kcal]").TextContentAsync()).Should().Be("2740", "310 g of oil at 884 kcal per 100 g");
        phone.ShouldHaveNoErrors();
    }

    /// <summary>
    /// The amount field's enlarged tap area once covered the input: a tap focused it through the label with the caret at
    /// the start, so Backspace deleted nothing and typed digits went in front of the old amount.
    /// </summary>
    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task An_ingredients_amount_is_edited_by_tapping_it(string browser)
    {
        await using var phone = await app.SignedInPhoneAsync(browser);
        await phone.GoAsync($"/food/recipes/new?date={Today}&meal=Dinner");
        await phone.Page.Locator("[data-module=recipe-editor] input[name=q]").FillAsync("olive oil");
        var result = phone.Page.Locator("#recipe-search-results [data-recipe-add]").First;
        await result.WaitForAsync();
        await phone.Page.RunAndWaitForResponseAsync(() => result.TapAsync(), r => r.Url.Contains("/food/recipes/ingredient"));
        var grams = phone.Page.Locator("#recipe-rows .result input[name$='.Grams']").First;
        await grams.WaitForAsync();
        var before = await grams.InputValueAsync();
        // The new row slides in; measure it where it comes to rest.
        await phone.Page.Locator("#recipe-rows .result").First.EvaluateAsync("r => Promise.all(r.getAnimations({ subtree: true }).map(a => a.finished))");

        (await grams.EvaluateAsync<bool>("g => { const r = g.getBoundingClientRect(); return document.elementFromPoint(r.x + r.width / 2, r.y + r.height / 2) === g; }"))
            .Should().BeTrue("a tap on the amount reaches the field itself");
        var box = await Phone.BoxAsync(grams);
        await phone.Page.Touchscreen.TapAsync(box.X + box.Width - 2, box.Y + box.Height / 2);
        await phone.Page.Keyboard.PressAsync("Backspace");
        (await grams.InputValueAsync()).Should().Be(before[..^1], "the caret goes where the amount was tapped, after its last digit");
        phone.ShouldHaveNoErrors();
    }
}
