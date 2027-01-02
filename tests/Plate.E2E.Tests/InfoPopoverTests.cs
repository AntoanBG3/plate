using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;
using Plate.Core.Domain;
using Plate.Core.Time;

namespace Plate.E2E.Tests;

/// <summary>The explanations behind a ?, and the protein warning that isn't behind one, on a phone in Bulgarian.</summary>
public class InfoPopoverTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    /// <summary>Taps the ? with this name and checks that its text opens next to it, inside the screen.</summary>
    private static async Task OpensAsync(Phone phone, string name, string text)
    {
        var trigger = phone.Page.Locator($".info-btn[aria-label=\"{name}\"]:visible");
        (await trigger.CountAsync()).Should().Be(1, $"\"{name}\" is there once");
        await trigger.ScrollIntoViewIfNeededAsync();
        await phone.SettledAsync();
        // A section that rises in on first sight is transformed until it is done, and a fixed popover would follow it.
        await trigger.EvaluateAsync("""
            async e => {
                while (e.closest('.is-pending-rise, .is-rising')) await new Promise(requestAnimationFrame);
            }
            """);
        var popover = trigger.Locator("xpath=following-sibling::*[1]");
        (await popover.IsVisibleAsync()).Should().BeFalse("the text waits for a tap");
        await trigger.TapAsync();
        await phone.Page.Locator(".info-popover.is-open", new() { HasTextString = text }).WaitForAsync();
        await popover.EvaluateAsync("e => Promise.all(e.getAnimations().map(a => a.finished))");

        var (button, box, screen) = (await Phone.BoxAsync(trigger), await Phone.BoxAsync(popover), phone.Page.ViewportSize!);
        box.X.Should().BeGreaterThanOrEqualTo(0);
        (box.X + box.Width).Should().BeLessThanOrEqualTo(screen.Width);
        box.Y.Should().BeGreaterThanOrEqualTo(0);
        (box.Y + box.Height).Should().BeLessThanOrEqualTo(screen.Height);
        var gap = box.Y > button.Y ? box.Y - (button.Y + button.Height) : button.Y - (box.Y + box.Height);
        gap.Should().BeInRange(0, 12, $"\"{name}\" opens beside its button");
        (await phone.Page.EvaluateAsync<bool>("() => document.activeElement?.matches('input') ?? false")).Should().BeFalse("a ? in a label doesn't open the keyboard");
        await trigger.TapAsync();
        await phone.Page.WaitForFunctionAsync("() => !document.querySelector('.info-popover.is-open')");
    }

    [Theory]
    [InlineData(E2EFixture.Chromium, 390)]
    [InlineData(E2EFixture.WebKit, 320)]
    public async Task Each_explanation_opens_beside_its_question_mark(string browser, int width)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, width);
        await phone.WithTargetsAsync(app, bulgarian: true);
        var userId = await app.UserIdAsync(phone);
        var today = UserClock.Today(DateTimeOffset.UtcNow, UserProfile.DefaultTimeZoneId);
        var food = new FoodItem
        {
            Name = "Домашна боб чорба с наденица и чубрица", OwnerUserId = userId, AddedByUserId = userId, Source = FoodSource.Manual,
            KcalPer100g = 50, ProteinPer100g = 5, CarbsPer100g = 5, FatPer100g = 1,
        };
        await using (var db = app.Db.CreateContext(userId))
        {
            db.FoodItems.Add(food);
            db.FoodLog.AddRange(Enumerable.Range(1, 6).Select(day => new FoodLogEntry { UserId = userId, Date = today.AddDays(-day), Meal = Meal.Lunch, Description = "Обяд", Grams = 100, Kcal = 1800, ProteinG = 120, CarbsG = 200, FatG = 60 }));
            await db.SaveChangesAsync();
        }

        const string week = "За 7-те дни преди днес";
        await phone.GoAsync("/food");
        await OpensAsync(phone, "За тази седмица", week);
        await phone.GoAsync("/progress");
        await OpensAsync(phone, "За тази седмица", week);
        await phone.FitsAsync("/progress/measurements/new", "main .btn");
        await OpensAsync(phone, "За измерването на талията", "Измервай талията");
        await phone.FitsAsync("/settings/foods", "main .btn");
        await OpensAsync(phone, "За твоите храни", "Храните с отметка „Споделена“");
        await phone.FitsAsync($"/settings/foods/{food.Id}", "main .btn");
        await OpensAsync(phone, "За промяната на храна", "Промяната важи");
        await phone.GoAsync("/settings/foods/new");
        (await phone.Page.Locator(".info-btn").CountAsync()).Should().Be(0, "a new food has nothing logged yet");

        var template = await phone.CreateTemplateAsync(app, "Гърди", "Bench press");
        await phone.GoAsync($"/train/templates/{template}");
        await phone.TapAsync("main [data-menu-trigger]");
        await phone.TapAsync("main [data-sheet-open=exercise-sheet]");
        await phone.Page.Locator("#ex-increment").WaitForAsync();
        await phone.AnimationsDoneAsync("#exercise-sheet");
        await OpensAsync(phone, "За увеличението на тежестта", "Остави празно");

        await phone.FitsAsync("/food/add?meal=Lunch&tab=recent", "main .info-btn");
        await OpensAsync(phone, "За рецептите", "Въведи съставките");
        await phone.FitsAsync("/progress/report", "main .info-btn");
        await OpensAsync(phone, "За статистиката", "Обемът на тренировките е");
        await phone.FitsAsync("/settings/training", "main .info-btn");
        await OpensAsync(phone, "За усилието", "от 5 до 10");
        await phone.FitsAsync("/settings/notifications", "main .info-btn");
        await OpensAsync(phone, "За напомнянето за измерване", "за които още няма измерване");
        await OpensAsync(phone, "За известията за почивка", "изисква връзка с интернет");
        await phone.FitsAsync("/settings/exercises/new", "main .info-btn");
        await OpensAsync(phone, "За упражненията със задържане", "броят в секунди");
        await phone.TapAsync(".info-btn");
        await phone.TapAsync(".info-popover.is-open p");
        (await phone.Page.Locator("#timed").IsCheckedAsync()).Should().BeFalse("neither the ? in the label nor its text turns the switch on");
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task A_protein_value_too_low_from_65_warns_under_the_field_without_a_tap()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        await phone.WithTargetsAsync(app, bulgarian: true);
        var userId = await app.UserIdAsync(phone);
        await using (var db = app.Db.CreateContext(userId))
        {
            await db.Profiles.ExecuteUpdateAsync(p => p.SetProperty(x => x.BirthYear, 1950));
        }

        await phone.GoAsync("/settings/goal");
        var warning = phone.Page.Locator("#protein-warning p");
        (await warning.CountAsync()).Should().Be(0);
        async Task SetAsync(string value)
        {
            await phone.Page.FillAsync("#protein", value);
            await phone.Page.Locator("#protein").BlurAsync();
        }

        await SetAsync("1");
        await warning.WaitForAsync();
        var (field, text) = (await Phone.BoxAsync(phone.Page.Locator("#protein")), await Phone.BoxAsync(warning));
        (text.Y - (field.Y + field.Height)).Should().BeInRange(0, 24, "it is under the field");
        await SetAsync("1.6");
        await warning.WaitForAsync(new() { State = WaitForSelectorState.Detached });
        phone.ShouldHaveNoErrors();
    }
}
