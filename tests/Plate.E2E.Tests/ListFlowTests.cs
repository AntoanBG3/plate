using FluentAssertions;
using Plate.Core.Domain;

namespace Plate.E2E.Tests;

/// <summary>Searching, sorting and turning the pages of the long lists on a phone (SPEC 14.15).</summary>
public class ListFlowTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task The_history_is_sorted_and_turned_and_its_menus_still_work(string browser)
    {
        var (email, password) = await app.App.CreateUserAsync();
        var start = new DateTimeOffset(2026, 1, 1, 8, 0, 0, TimeSpan.Zero);
        await using (var db = app.Db.CreateContext(null))
        {
            var userId = db.Users.Single(u => u.Email == email).Id;
            db.Sessions.AddRange(Enumerable.Range(0, 35).Select(i => new WorkoutSession { UserId = userId, StartedAt = start.AddDays(i), EndedAt = start.AddDays(i).AddMinutes(20 + i) }));
            await db.SaveChangesAsync();
        }

        await using var phone = await app.PhoneAsync(browser, 390);
        await phone.SignInDirectlyAsync(email, password);
        var page = phone.Page;
        await phone.FitsAsync("/train/history", "#results button, .btn, .select");

        await phone.NavigateByAsync(() => page.Locator("[rel=next]").TapAsync());
        (await page.Locator("#results .row").CountAsync()).Should().Be(5);

        // Choosing an order starts again from the first page.
        await page.Locator("select[name=sort]").SelectOptionAsync("Longest");
        await page.WaitForURLAsync(url => url.EndsWith("?sort=Longest", StringComparison.Ordinal));
        var first = page.Locator("#results .row").First;
        (await first.InnerTextAsync()).Should().Contain("54 min");
        (await page.Locator("#results .section-header").CountAsync()).Should().Be(0, "the longest workouts aren't grouped by month");

        await first.Locator("[data-menu-trigger]").TapAsync();
        await phone.NavigateByAsync(() => first.Locator("a[href$='/summary']").TapAsync());
        page.Url.Should().EndWith("/summary");
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task Your_foods_follow_the_search_and_the_order()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        var page = phone.Page;
        foreach (var (name, kcal) in new[] { ("Lentil soup", "60"), ("Banana bread", "320"), ("Lentil salad", "140") })
        {
            await phone.GoAsync("/settings/foods/new");
            await page.Locator("#name").FillAsync(name);
            foreach (var (field, value) in new[] { ("kcal", kcal), ("protein", "5"), ("carbs", "5"), ("fat", "2") })
            {
                await page.Locator($"#{field}").FillAsync(value);
            }

            await phone.NavigateByAsync(() => page.Locator("main form button[type=submit]").First.TapAsync());
        }

        await phone.FitsAsync("/settings/foods", "main .row-link, .btn, .select");
        await page.Locator("select[name=sort]").SelectOptionAsync("MostEnergy");
        await page.Locator("#results .row-title").First.GetByText("Banana bread").WaitForAsync();
        await page.Locator("input[name=q]").FillAsync("lentil");
        await page.Locator("[data-total]", new() { HasText = "2 foods" }).WaitForAsync();
        (await page.Locator("#results .row-title").AllInnerTextsAsync()).Should().Equal("Lentil salad", "Lentil soup");
        (await page.EvaluateAsync<string>("() => document.activeElement.name")).Should().Be("q", "the field keeps the focus while the list changes");
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task An_administrator_finds_an_account_and_stays_with_it_after_making_it_a_trainer()
    {
        await using var phone = await PasswordResetTests.AdminPhoneAsync(app);
        var (email, _) = await app.App.CreateUserAsync();
        var page = phone.Page;
        await phone.FitsAsync("/admin/users", "main .btn, main .select");

        await page.Locator("input[name=q]").FillAsync(email);
        await page.Locator("[data-total]", new() { HasText = "1 account" }).WaitForAsync();
        await page.WaitForURLAsync(url => url.Contains("q=", StringComparison.Ordinal));
        await page.GetByText("Make trainer", new() { Exact = true }).TapAsync();
        await phone.AnimationsDoneAsync("#confirm-sheet .sheet-panel");
        await phone.NavigateByAsync(() => page.Locator("#confirm-sheet [data-confirm-yes]").TapAsync());

        (await page.Locator("input[name=q]").InputValueAsync()).Should().Be(email);
        (await page.Locator(".feedback-item").AllInnerTextsAsync()).Should().ContainSingle().Which.Should().Contain("Trainer");
        await page.Locator("select[name=role]").SelectOptionAsync("Administrators");
        await page.GetByText("No account matches.").WaitForAsync();
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task The_food_search_gets_longer_where_it_is()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        await using (var db = app.Db.CreateContext(null))
        {
            db.FoodItems.AddRange(Enumerable.Range(1, 30).Select(i => new FoodItem { Name = $"{tag} {i:00}", Source = FoodSource.Reference, KcalPer100g = 100 }));
            await db.SaveChangesAsync();
        }

        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        var foods = phone.Page.Locator("#search-results form.portion");
        await phone.GoAsync($"/food/add?meal=Lunch&tab=search&q={tag}");
        (await foods.CountAsync()).Should().Be(20);
        await phone.Page.Locator("[data-more]").TapAsync();
        await foods.Nth(29).WaitForAsync();
        (await phone.Page.Locator("[data-more]").CountAsync()).Should().Be(0, "there are no more");
        phone.ShouldHaveNoErrors();
    }
}
