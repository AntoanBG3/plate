using System.Globalization;
using FluentAssertions;
using Plate.Core.Domain;
using Plate.Core.Time;
using Microsoft.Playwright;

namespace Plate.E2E.Tests;

/// <summary>Measurements from Today to a changed and a deleted one (SPEC 7, Measurements), on a phone in Bulgarian.</summary>
public class MeasurementFlowTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    private const string List = "/progress/measurements";

    private static DateOnly Today => UserClock.Today(DateTimeOffset.UtcNow, UserProfile.DefaultTimeZoneId);

    private static string Day(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task A_measurement_is_added_for_an_earlier_day_changed_and_deleted(string browser)
    {
        await using var phone = await app.SignedInPhoneAsync(browser);
        await phone.WithTargetsAsync(app, bulgarian: true);
        ILocator Row(string text) => phone.Page.Locator("main .row-link", new() { HasTextString = text });
        Task SaveAsync() => phone.TapAsync("main form button[type=submit]");

        // Today's weight goes in from Today, as before, and is in the history.
        await phone.GoAsync("/today");
        await phone.Page.FillAsync("#weightKg", "81");
        await phone.NavigateByAsync(() => phone.TapAsync("form[action='/today/weight'] button[type=submit]"), "/today");
        await phone.NavigateByAsync(() => phone.TapAsync($"main a[href='{List}']"), List);
        (await Row("81 кг").CountAsync()).Should().Be(1);

        // A new one starts at yesterday, since today is measured. Today again is refused on the spot, and what was typed stays.
        await phone.NavigateByAsync(() => phone.TapAsync($"a[href='{List}/new']"), $"{List}/new");
        (await phone.Page.InputValueAsync("#date")).Should().Be(Day(Today.AddDays(-1)));
        (await Row("За днес вече има измерване").CountAsync()).Should().Be(1);
        await phone.Page.FillAsync("#date", Day(Today));
        await phone.Page.FillAsync("#weightKg", "81,6");
        await phone.Page.FillAsync("#waistCm", "88,5");
        await SaveAsync();
        await phone.Page.Locator("#toast", new() { HasTextString = "За този ден вече има измерване." }).WaitForAsync();
        (await phone.Page.InputValueAsync("#weightKg")).Should().Be("81,6");
        await phone.Page.FillAsync("#date", Day(Today.AddDays(-2)));
        await phone.NavigateByAsync(SaveAsync, List);
        (await phone.Page.Locator(".banner").TextContentAsync()).Should().Contain("Измерването е запазено.");
        (await Row("81.6 кг").TextContentAsync()).Should().Contain("Талия 88.5 см");

        await phone.NavigateByAsync(() => Row("81.6 кг").TapAsync());
        (await phone.Page.InputValueAsync("#date")).Should().Be(Day(Today.AddDays(-2)));
        await phone.Page.FillAsync("#weightKg", "81.4");
        await phone.NavigateByAsync(SaveAsync, List);
        (await Row("81.6 кг").CountAsync()).Should().Be(0);

        await phone.NavigateByAsync(() => Row("81.4 кг").TapAsync());
        await phone.TapAsync("form[action$='/delete'] button");
        await phone.NavigateByAsync(() => phone.TapAsync("#confirm-sheet [data-confirm-yes]"), List);
        (await phone.Page.Locator("main .row-link").AllTextContentsAsync()).Should().ContainSingle().Which.Should().Contain("81 кг");
        phone.Errors.Should().OnlyContain(e => e.Contains("400"), "the refused day is the one error the console may hold");
    }

    [Fact]
    public async Task The_measurement_pages_fit_a_small_phone()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium, width: 320);
        await phone.WithTargetsAsync(app, bulgarian: true);
        await phone.FitsAsync(List);
        await phone.PostAsync(List, new() { ["date"] = Day(Today), ["weightKg"] = "181.25", ["waistCm"] = "112.5" });

        await phone.FitsAsync(List);
        var measurement = (await phone.Page.Locator("main .list .row-link").GetAttributeAsync("href"))!;
        await phone.FitsAsync($"{List}/new", "main .row-link, main button, main input:not([type=hidden])");
        await phone.FitsAsync(measurement, "main button, main input:not([type=hidden])");
        await phone.FitsAsync("/progress", $"main a[href='{List}']");
        await phone.FitsAsync("/today", $"main a[href='{List}']");
        phone.ShouldHaveNoErrors();
    }
}
