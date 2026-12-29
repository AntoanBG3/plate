using FluentAssertions;
using Plate.Core.Analytics;
using Plate.Core.Domain;
using Plate.Core.Time;
using Microsoft.EntityFrameworkCore;

namespace Plate.E2E.Tests;

/// <summary>The pages that need an OpenRouter key, against stubbed models (AiStubs.cs); QA couldn't test them (Phase 11).</summary>
public class AiPathTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    [Fact]
    public async Task The_setup_chat_fills_the_card_and_saves_the_profile()
    {
        var (email, password) = await app.App.CreateUserAsync(onboarded: false);
        await using var phone = await app.PhoneAsync(E2EFixture.Chromium, ai: true);
        await phone.SignInAsync(email, password);
        await phone.GoAsync("/welcome");

        await phone.NavigateByAsync(() => phone.Page.Locator("button", new() { HasText = "Let's set you up" }).TapAsync());
        await phone.Page.FillAsync("#setup-text", "I'm a 30-year-old man, 180 cm, 80 kg, desk job, want to keep my weight.");
        await phone.NavigateByAsync(() => phone.Page.Locator("[data-composer] button[type=submit]").TapAsync());
        (await phone.Page.Locator("main").InnerTextAsync()).Should().Contain("Thanks, that's everything I need.");
        await phone.Page.Locator(".reply-chip", new() { HasText = "Looks right" }).WaitForAsync();

        // The card under the chat holds what the model learned; Save goes through the same checks as Settings.
        (await phone.Page.InputValueAsync("[data-setup-form] [name=heightCm]")).Should().Be("180");
        // Save ends the card; scrolled only just into view it sits under the pinned text field, so bring it to the
        // middle of the screen first, as a user scrolling to it would, rather than leaning on Playwright's retries.
        var save = phone.Page.Locator("[data-setup-form] button[type=submit]");
        await save.EvaluateAsync("b => b.scrollIntoView({ block: 'center' })");
        await phone.NavigateByAsync(() => save.TapAsync());
        var posts = string.Join(", ", phone.Requests.Where(r => r.StartsWith("POST ", StringComparison.Ordinal)));
        new Uri(phone.Page.Url).AbsolutePath.Should().Be("/today",
            $"Save should finish the setup (sent: {posts}; errors shown: {string.Join(" ", await phone.Page.Locator("[role=alert]").AllTextContentsAsync())})");

        await using var db = app.Db.CreateContext(null);
        var id = await app.UserIdAsync(phone);
        var profile = await db.Profiles.IgnoreQueryFilters().AsNoTracking().SingleAsync(p => p.UserId == id);
        profile.OnboardedAt.Should().NotBeNull();
        profile.HeightCm.Should().Be(180);
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task A_setup_message_that_cannot_be_sent_goes_back_into_the_field()
    {
        var (email, password) = await app.App.CreateUserAsync(onboarded: false);
        await using var phone = await app.PhoneAsync(E2EFixture.Chromium, ai: true);
        await phone.SignInAsync(email, password);
        await phone.GoAsync("/welcome");
        await phone.NavigateByAsync(() => phone.Page.Locator("button", new() { HasText = "Let's set you up" }).TapAsync());
        await phone.Page.RouteAsync("**/welcome/message", route => route.FulfillAsync(new() { Status = 429 }));

        await phone.Page.FillAsync("#setup-text", "I'm 30");
        await phone.Page.Locator("[data-composer] button[type=submit]").TapAsync();
        await phone.Page.Locator("#toast:not([hidden])").WaitForAsync();

        await phone.Page.WaitForFunctionAsync("() => document.querySelector('#setup-text').value === \"I'm 30\" && !document.querySelector('.msg.typing')");
        (await phone.Page.Locator(".msg.from-me").CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Today_loads_last_weeks_summary_after_the_page()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium, ai: true);
        var lastMonday = IsoWeek.Of(UserClock.Today(DateTimeOffset.UtcNow, UserProfile.DefaultTimeZoneId)).Previous().Monday;
        await using (var db = app.Db.CreateContext(null))
        {
            var id = await app.UserIdAsync(phone);
            for (var i = 0; i < 3; i++)
            {
                db.Bodyweights.Add(new BodyweightEntry { UserId = id, Date = lastMonday.AddDays(i * 2), WeightKg = 80m - i * 0.2m });
            }

            await db.SaveChangesAsync();
        }

        await phone.GoAsync("/today");
        var card = phone.Page.Locator(".weekly-summary:not(.loading)");
        await card.WaitForAsync();
        (await card.InnerTextAsync()).Should().Contain("You weighed in 3 times last week.").And.Contain("Weigh in every morning.");
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task Typed_food_is_parsed_by_the_model_and_an_unknown_food_is_its_estimate()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium, ai: true);
        var today = UserClock.Today(DateTimeOffset.UtcNow, UserProfile.DefaultTimeZoneId).ToString("yyyy-MM-dd");
        await phone.GoAsync($"/food/add?date={today}&meal=Lunch");
        await phone.Page.FillAsync("#text", "a banana and a bowl of zorblax qwimbly");
        await phone.NavigateByAsync(() => phone.Page.Locator("form[action='/food/parse'] button[type=submit]").TapAsync());

        var rows = phone.Page.Locator(".result");
        (await rows.CountAsync()).Should().Be(2);
        // The matched banana gets the namer's short name and status; the full database name is under it.
        (await rows.Nth(0).Locator("textarea[name$='Description']").InputValueAsync()).Should().Be("Banana");
        (await rows.Nth(0).Locator("[data-status]").TextContentAsync()).Should().Be("raw");
        (await rows.Nth(0).Locator("[data-using]").TextContentAsync()).Should().StartWith("Database: Bananas");
        // Nothing in the database is like it, so the row keeps the model's own numbers.
        (await rows.Nth(1).InnerTextAsync()).Should().Contain("AI estimate").And.NotContain("Database:");
        // Only an estimate says where its numbers come from, among its values per 100 g.
        (await rows.Nth(0).Locator("[data-ai-values]").GetAttributeAsync("hidden")).Should().NotBeNull();
        (await rows.Nth(1).Locator("[data-ai-values]").GetAttributeAsync("hidden")).Should().BeNull();

        await phone.NavigateByAsync(() => phone.Page.Locator("form[action='/food/confirm'] button[type=submit]").Last.TapAsync());
        await using var db = app.Db.CreateContext(await app.UserIdAsync(phone));
        (await db.FoodLog.Select(e => e.AiModel).ToListAsync()).Should().Equal("test/parser", "test/parser");
        phone.ShouldHaveNoErrors();
    }
}
