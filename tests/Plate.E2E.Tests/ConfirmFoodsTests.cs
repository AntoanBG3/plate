using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Plate.Core.Domain;

namespace Plate.E2E.Tests;

/// <summary>The confirmation list after typing what was eaten (SPEC 7 Food, Phase 11).</summary>
public class ConfirmFoodsTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    [Fact]
    public async Task A_row_can_be_switched_to_another_food_and_saves_with_it()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        var userId = await app.UserIdAsync(phone);
        var ownName = $"Brown rice {Guid.NewGuid():N}"[..18] + ", raw";
        await using (var seed = app.Db.CreateContext(userId))
        {
            seed.FoodItems.Add(new FoodItem
            {
                Name = ownName,
                OwnerUserId = userId,
                Source = FoodSource.Manual,
                KcalPer100g = 362,
                ProteinPer100g = 7.5m,
                CarbsPer100g = 76,
                FatPer100g = 2.7m,
            });
            await seed.SaveChangesAsync();
        }

        await phone.GoAsync("/food/add?meal=Lunch&tab=text");
        await phone.Page.Locator("textarea[name=text], input[name=text]").First.FillAsync("150 g cooked rice");
        await phone.NavigateByAsync(() => phone.Page.Locator("form[action='/food/parse'] button[type=submit]").First.TapAsync());

        // The row is named after the database food it matched, with its state beside it.
        var row = phone.Page.Locator(".result").First;
        var name = row.Locator("textarea[name$='Description']");
        var matched = await name.InputValueAsync();
        matched.Should().NotBe("cooked rice");
        (await row.GetAttributeAsync("data-source")).Should().Be("usda");
        (await row.Locator("[data-source-label]").TextContentAsync()).Should().Be("USDA");
        (await row.Locator("[data-using]").TextContentAsync()).Should().Be($"Database: {matched}");
        (await row.Locator("[data-status]").TextContentAsync()).Should().Be("cooked");

        // The sheet opens already searching for the row's name. Typing waits for that answer: the tap's click sets the
        // field and starts that search, and text typed before the click has run would be replaced by it.
        await phone.Page.RunAndWaitForResponseAsync(() => row.Locator("[data-change-food]").TapAsync(), r => r.Url.Contains("/food/candidates"));
        var search = phone.Page.Locator("#change-food-sheet [data-change-search]");
        await phone.Page.RunAndWaitForResponseAsync(() => search.FillAsync(ownName), r => r.Url.Contains("/food/candidates") && r.Url.Contains("Brown"));
        await phone.Page.WaitForFunctionAsync("() => !document.querySelector('#change-food-results.htmx-settling, #change-food-results.htmx-swapping')");
        var first = phone.Page.Locator("#change-food-results [data-candidate]").First;
        await first.WaitForAsync(new() { Timeout = 5000 });
        var pickedId = int.Parse((await first.GetAttributeAsync("data-candidate"))!);
        var pickedName = await first.GetAttributeAsync("data-name");
        var pickedStatus = await first.GetAttributeAsync("data-status");
        await first.TapAsync();

        (await row.GetAttributeAsync("data-source")).Should().Be("mine", "the card says where the new food's values come from");
        (await row.Locator("[data-source-label]").TextContentAsync()).Should().Be("Your food");

        (await row.Locator("[data-using]").TextContentAsync()).Should().Be($"Database: {pickedName}");
        (await name.InputValueAsync()).Should().Be(pickedName, "the row is renamed after the food picked");
        (await row.Locator("[data-status]").IsHiddenAsync()).Should().Be(string.IsNullOrEmpty(pickedStatus));
        await phone.NavigateByAsync(() => phone.Page.Locator("form[action='/food/confirm'] button[type=submit]").Last.TapAsync());

        await using var db = app.Db.CreateContext(null);
        var saved = await db.FoodLog.IgnoreQueryFilters().OrderByDescending(e => e.Id).FirstAsync();
        saved.FoodItemId.Should().Be(pickedId);
        saved.Description.Should().Be(pickedName);
        saved.Status.Should().Be(string.IsNullOrEmpty(pickedStatus) ? null : pickedStatus);

        // The food log shows the name on its own line and "150 g · protein" under it, with the status chip.
        var logged = phone.Page.Locator(".swipe-row .fd-entry").Last;
        (await logged.Locator(".entry-title").TextContentAsync()).Should().Be(pickedName);
        (await logged.Locator(".fd-meta").TextContentAsync()).Should().StartWith("150 g ·");
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task A_counted_amount_follows_the_food_picked_for_its_row_until_the_grams_are_edited()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        await phone.GoAsync("/food/add?meal=Breakfast&tab=text");
        await phone.Page.Locator("textarea[name=text], input[name=text]").First.FillAsync("две закуски със сирене с лютеница от лидл");
        await phone.NavigateByAsync(() => phone.Page.Locator("form[action='/food/parse'] button[type=submit]").First.TapAsync());

        var row = phone.Page.Locator(".result").First;
        var grams = row.Locator("input[name$='Grams']");
        (await grams.InputValueAsync()).Should().Be("180", "two pieces of 90 g");
        (await row.Locator(".result-notes").TextContentAsync()).Should().Contain("estimated from the recipe");

        async Task PickAsync(string query, string piece)
        {
            await phone.Page.RunAndWaitForResponseAsync(() => row.Locator("[data-change-food]").TapAsync(), r => r.Url.Contains("/food/candidates"));
            var search = phone.Page.Locator("#change-food-sheet [data-change-search]");
            await phone.Page.RunAndWaitForResponseAsync(() => search.FillAsync(query), r => r.Url.Contains("/food/candidates") && r.Url.Contains(Uri.EscapeDataString(query.Split(' ')[0])));
            await phone.Page.WaitForFunctionAsync("() => !document.querySelector('#change-food-results.htmx-settling, #change-food-results.htmx-swapping')");
            var pick = phone.Page.Locator($"#change-food-results [data-candidate][data-piece='{piece}']").First;
            await pick.WaitForAsync(new() { Timeout = 5000 });
            await pick.TapAsync();
        }

        await PickAsync("кроасан с масло", "57");
        (await grams.InputValueAsync()).Should().Be("114", "two croissants of 57 g");
        (await row.Locator("[data-qty-count]").TextContentAsync()).Should().Be("2 pcs");
        (await row.Locator("[data-piece-note]").TextContentAsync()).Should().Be("1 pc ≈ 57 g");
        (await row.Locator(".result-notes").TextContentAsync()).Should().NotContain("estimated from the recipe", "the croissant's values are from its label");

        // Counted in grams, the amount is the user's and stays when the food changes.
        await row.Locator("[data-qty-mode='grams']").TapAsync();
        await grams.FillAsync("100");
        await PickAsync("закуска с гауда", "90");
        (await grams.InputValueAsync()).Should().Be("100", "grams the user typed are kept");
    }

    [Fact]
    public async Task Review_survives_reload_and_back()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        await phone.GoAsync("/food/add?meal=Lunch&tab=text");
        await phone.Page.Locator("#text").FillAsync("150 g cooked rice");
        await phone.NavigateByAsync(() => phone.Page.Locator("form[action='/food/parse'] button[type=submit]").First.TapAsync());
        (await phone.Page.Locator("form[action='/food/confirm']").CountAsync()).Should().Be(1);
        var name = phone.Page.Locator(".card-name").First;
        await name.FillAsync("My rice");
        (await phone.Page.ReloadAsync())!.Status.Should().Be(200);
        (await name.InputValueAsync()).Should().Be("My rice");
        await phone.NavigateByAsync(() => phone.Page.Locator(".tabbar a[href='/train']").TapAsync());
        await phone.NavigateByAsync(() => phone.Page.EvaluateAsync("history.back()"));
        (await name.InputValueAsync()).Should().Be("My rice");

        var id = await phone.Page.Locator("form[action='/food/confirm'] [name=requestId]").InputValueAsync();
        await phone.NavigateByAsync(() => phone.Page.Locator("form[action='/food/confirm'] button[type=submit]").TapAsync());
        (await phone.Page.EvaluateAsync<bool>("id => !!JSON.parse(sessionStorage.getItem('plate.food-reviews.' + document.documentElement.dataset.userId) || '{}')[id]", id)).Should().BeFalse();
        await phone.NavigateByAsync(() => phone.Page.EvaluateAsync("history.back()"));
        (await phone.Page.Locator("form[action='/food/confirm']").CountAsync()).Should().Be(0);
        (await phone.Page.ContentAsync()).Should().Contain("These foods were already saved.");
    }

    [Fact]
    public async Task A_weighed_staple_asks_whether_it_was_cooked_and_saves_the_answer()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        await phone.GoAsync("/food/add?meal=Dinner&tab=text");
        await phone.Page.Locator("textarea[name=text], input[name=text]").First.FillAsync("200 г басмати ориз");
        await phone.NavigateByAsync(() => phone.Page.Locator("form[action='/food/parse'] button[type=submit]").First.TapAsync());

        var row = phone.Page.Locator(".result").First;
        var question = row.Locator("[data-state-choice]");
        (await question.Locator(".footnote").TextContentAsync()).Should().Be("When did you weigh it?");
        var before = question.Locator("[data-state=raw]");
        var after = question.Locator("[data-state=cooked]");
        (await before.GetAttributeAsync("aria-pressed")).Should().Be("true", "the basmati the ranking found is dry rice");
        var dryKcal = await row.Locator("[data-macro='kcal']").TextContentAsync();

        await after.TapAsync();
        (await after.GetAttributeAsync("aria-pressed")).Should().Be("true");
        (await row.Locator("[data-macro='kcal']").TextContentAsync()).Should().NotBe(dryKcal, "cooked rice has about a third of the energy");
        (await row.Locator(".result-notes").TextContentAsync()).Should().Contain("Counted as weighed after cooking.");
        var cookedId = int.Parse((await after.GetAttributeAsync("data-choice-food"))!);
        (await row.Locator("input[name$='FoodItemId']").InputValueAsync()).Should().Be(cookedId.ToString());

        await phone.NavigateByAsync(() => phone.Page.Locator("form[action='/food/confirm'] button[type=submit]").Last.TapAsync());
        await using var db = app.Db.CreateContext(null);
        var saved = await db.FoodLog.IgnoreQueryFilters().OrderByDescending(e => e.Id).FirstAsync();
        saved.FoodItemId.Should().Be(cookedId);
        saved.Grams.Should().Be(200);
        (saved.Kcal / 2).Should().BeLessThan(200, "the cooked values were saved");
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task An_unmatched_row_refines_asynchronously_without_clobbering_typed_grams()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium, ai: true);
        await phone.GoAsync("/food/add?meal=Lunch&tab=text");
        await phone.Page.Locator("textarea[name=text], input[name=text]").First.FillAsync("banana and zorblax");
        var release = new TaskCompletionSource();
        await phone.Page.RouteAsync("**/food/review/*/estimate*", async route =>
        {
            await release.Task;
            await route.ContinueAsync();
        });
        await phone.NavigateByAsync(() => phone.Page.Locator("form[action='/food/parse'] button[type=submit]").First.TapAsync());

        // Check foods renders right away with the unmatched row refining in the background.
        var unmatched = phone.Page.Locator(".result").Nth(1);
        var grams = unmatched.Locator("input[name$='Grams']");
        await grams.FillAsync("200");

        // A save that fails leaves the page, and the estimate still on its way must arrive.
        await phone.Page.RouteAsync("**/food/confirm", route => route.FulfillAsync(new() { Status = 503 }), new() { Times = 1 });
        await phone.Page.Locator("form[action='/food/confirm'] button[type=submit]").Last.TapAsync();
        await phone.Page.Locator("#toast:not([hidden])").WaitForAsync();
        (await phone.Page.Locator("[data-estimating]").CountAsync()).Should().BeGreaterThan(0);
        release.SetResult();

        // Wait for the background estimator to finish and clear the indicator.
        await phone.Page.WaitForFunctionAsync("() => !document.querySelector('[data-estimating]')", null, new() { Timeout = 10_000 });
        (await grams.InputValueAsync()).Should().Be("200", "grams edited while the estimate was in flight are preserved");
        (await unmatched.Locator("[data-macro='kcal']").TextContentAsync()).Should().Be("480", "totals recompute against the user's 200 g");
        (await unmatched.Locator("[data-macro='protein']").TextContentAsync()).Should().Be("28 g");
        (await unmatched.Locator("input[name$='Kcal']").InputValueAsync()).Should().Be("240");

        // Reloading the review keeps the persisted estimate without restarting the background request.
        await phone.Page.ReloadAsync();
        (await phone.Page.Locator("[data-estimating]").CountAsync()).Should().Be(0);
        (await phone.Page.Locator(".result").Nth(1).Locator("input[name$='Kcal']").InputValueAsync()).Should().Be("240");
        phone.Errors.Should().OnlyContain(e => e.Contains("503"), "only the save made to fail");
    }

    [Fact]
    public async Task A_counted_row_steps_by_half_a_piece_and_its_count_follows_the_grams()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium, width: 320);
        await phone.GoAsync("/food/add?meal=Snack&tab=text");
        await phone.Page.Locator("#text").FillAsync("a banana");
        await phone.NavigateByAsync(() => phone.Page.Locator("form[action='/food/parse'] button[type=submit]").First.TapAsync());

        var row = phone.Page.Locator(".result").First;
        var grams = row.Locator("input[name$='Grams']");
        var count = row.Locator("[data-qty-count]");
        var sub = row.Locator("[data-qty-sub]");
        decimal Grams(string value) => decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture);

        (await count.TextContentAsync()).Should().Be("1 pc");
        var piece = Grams(await grams.InputValueAsync());
        (await sub.TextContentAsync()).Should().Be($"{piece.ToString(System.Globalization.CultureInfo.InvariantCulture)} g");
        var overflow = await phone.Page.EvaluateAsync<double>("() => document.documentElement.scrollWidth - window.innerWidth");
        overflow.Should().BeLessThanOrEqualTo(0, "the stepper and the unit switch fit at 320 px");

        await row.Locator("[data-qty-step='1']").TapAsync();
        (await count.TextContentAsync()).Should().Be("1.5 pcs");
        Grams(await grams.InputValueAsync()).Should().Be(Math.Round(piece * 1.5m, 1));

        await phone.Page.ReloadAsync();
        (await count.TextContentAsync()).Should().Be("1.5 pcs");
        Grams(await grams.InputValueAsync()).Should().Be(Math.Round(piece * 1.5m, 1));

        // Typed grams are the amount: the count is read from them, never kept beside them (one banana showed 4 pcs).
        await row.Locator("[data-qty-mode='grams']").TapAsync();
        await grams.FillAsync((piece * 2).ToString(System.Globalization.CultureInfo.InvariantCulture));
        (await sub.TextContentAsync()).Should().Be("≈ 2 pcs");
        await row.Locator("[data-qty-mode='units']").TapAsync();
        (await count.TextContentAsync()).Should().Be("2 pcs");

        await row.Locator("[data-qty-step='-1']").TapAsync();
        (await count.TextContentAsync()).Should().Be("1.5 pcs");
        await row.Locator("[data-qty-step='-1']").TapAsync();
        await row.Locator("[data-qty-step='-1']").TapAsync();
        (await count.TextContentAsync()).Should().Be("0.5 pcs");
        (await row.Locator("[data-qty-step='-1']").IsDisabledAsync()).Should().BeTrue("half a piece is the least");
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task A_drink_estimate_is_counted_and_saved_in_ml()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        await phone.GoAsync("/food/add?meal=Breakfast&tab=text");
        await phone.Page.Locator("#text").FillAsync("250 g zorblax coffee");
        await phone.NavigateByAsync(() => phone.Page.Locator("form[action='/food/parse'] button[type=submit]").First.TapAsync());

        var row = phone.Page.Locator(".result").First;
        (await row.GetAttributeAsync("class")).Should().Contain("in-millilitres", "the parser read it as a drink");
        (await row.Locator("[data-qty-grams]").InnerTextAsync()).Should().Contain("ml");

        await row.Locator(".card-check-input").UncheckAsync();
        (await phone.Page.Locator("[data-review-save]").IsDisabledAsync()).Should().BeTrue("nothing would be saved");
        await row.Locator(".card-check-input").CheckAsync();
        await phone.NavigateByAsync(() => phone.Page.Locator("form[action='/food/confirm'] button[type=submit]").Last.TapAsync());

        await using var db = app.Db.CreateContext(null);
        var saved = await db.FoodLog.IgnoreQueryFilters().OrderByDescending(e => e.Id).FirstAsync();
        saved.FoodItemId.Should().BeNull();
        saved.Unit.Should().Be(FoodUnit.Millilitres);
        saved.Grams.Should().Be(250);
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task Tapping_edit_text_returns_to_type_with_the_original_text_kept()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        await phone.GoAsync("/food/add?meal=Lunch&tab=text");
        await phone.Page.Locator("#text").FillAsync("200g chicken breast\na banana");
        await phone.NavigateByAsync(() => phone.Page.Locator("form[action='/food/parse'] button[type=submit]").First.TapAsync());

        await phone.NavigateByAsync(() => phone.Page.Locator(".topbar-back").TapAsync());
        (await phone.Page.Locator("#text").InputValueAsync()).Should().Be("200g chicken breast\na banana");
        phone.ShouldHaveNoErrors();
    }
}
