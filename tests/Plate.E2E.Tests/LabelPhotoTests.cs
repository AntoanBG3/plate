using Microsoft.EntityFrameworkCore;
using FluentAssertions;
using Microsoft.Playwright;
using Plate.Core.Domain;

namespace Plate.E2E.Tests;

/// <summary>Label photos in the browser: shrink, read, fill the form, share (SPEC 6.6, Phase 13).</summary>
public class LabelPhotoTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    private const string Manual = "/food/add?meal=Lunch&tab=manual";

    private static string Today => Plate.Core.Time.UserClock.Today(DateTimeOffset.UtcNow, UserProfile.DefaultTimeZoneId).ToString("yyyy-MM-dd");

    private static string Fixture(string name) => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "Fixtures", name));

    private static async Task PickAsync(Phone phone, string file, string selector = "[data-label-form] [data-label-photo]") =>
        await phone.Page.Locator(selector).First.SetInputFilesAsync(Fixture(file));

    private static Task FilledAsync(Phone phone) =>
        phone.Page.Locator(".label-read").WaitForAsync();

    [Fact]
    public async Task A_label_photo_fills_the_manual_form_and_saves()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium, ai: true);
        await phone.WithTargetsAsync(app, bulgarian: true);
        await phone.GoAsync(Manual);
        await phone.Page.SelectOptionAsync("#m-category", new SelectOptionValue { Label = "Напитки" });

        await phone.Page.Locator("[data-label-form] [data-label-photo]").First.SetInputFilesAsync(
            new FilePayload { Name = "label.jpg", MimeType = "image/jpeg", Buffer = Plate.Web.Tests.UploadFixtures.Read("gps.jpg") });
        await phone.Page.Locator("[data-label-form] .label-read").First.WaitForAsync();

        (await phone.Page.InputValueAsync("#m-category")).Should().Be("Drinks", "the choice made before the photo stays");
        (await phone.Page.InputValueAsync("#m-kcal")).Should().Be("38");
        (await phone.Page.InputValueAsync("#m-protein")).Should().Be("1.8");
        (await phone.Page.InputValueAsync("#m-name")).Should().Be("Айрян");
        (await phone.Page.Locator("[data-label-form] .label-read").First.InnerTextAsync()).Should().Contain(
            "Етикетът дава стойности на 100 мл, затова количествата на тази храна са в мл.");
        // The page scrolls to it, which left its first line under the top bar.
        await phone.Page.WaitForFunctionAsync("() => { const top = document.querySelector('.label-read').getBoundingClientRect().top; return top >= 44 && top < 120; }");

        // The label's column was per 100 ml, so the amounts are in ml; choosing per 100 g switches them back, and again.
        var unit = phone.Page.Locator("#m-grams + .unit");
        (await unit.InnerTextAsync()).Trim().Should().Be("мл");
        await phone.Page.Locator("[data-label-form] .segment", new() { HasText = "На 100 г" }).TapAsync();
        (await unit.InnerTextAsync()).Trim().Should().Be("г");
        await phone.Page.Locator("[data-label-form] .segment", new() { HasText = "На 100 мл" }).TapAsync();
        (await unit.InnerTextAsync()).Trim().Should().Be("мл");

        await phone.Page.FillAsync("#m-grams", "250");
        await phone.NavigateByAsync(() => phone.Page.Locator("[data-label-form] button[type=submit]").TapAsync());
        new Uri(phone.Page.Url).AbsolutePath.Should().Be("/food");
        (await phone.Page.Locator("main").InnerTextAsync()).Should().Contain("Айрян").And.Contain("250 мл");
        await using var db = app.Db.CreateContext(null);
        var userId = await db.Users.Where(u => u.Email == phone.Email).Select(u => u.Id).SingleAsync();
        (await db.FoodItems.IgnoreQueryFilters().SingleAsync(f => f.AddedByUserId == userId)).Category.Should().Be(FoodCategory.Drinks);
        var stored = await db.LabelScans.IgnoreQueryFilters().Where(s => s.UserId == userId).SelectMany(s => s.Photos).SingleAsync();
        stored.Bytes.AsSpan().IndexOf("Exif"u8).Should().Be(-1);
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task After_a_barcode_miss_the_photo_fills_the_form_and_the_food_is_shared_by_default()
    {
        var code = BarcodeFieldTests.NewEan();
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium, ai: true);
        await phone.GoAsync($"/food/barcode?date={Today}&meal=Lunch&code={code}");

        await PickAsync(phone, "label.jpg");
        await FilledAsync(phone);
        (await phone.Page.Locator("[data-label-form] .list[data-share]").IsVisibleAsync()).Should().BeTrue();
        await phone.Page.FillAsync("#m-grams", "250");
        await phone.NavigateByAsync(() => phone.Page.Locator("[data-label-form] button[type=submit]").TapAsync());

        await using var other = await app.SignedInPhoneAsync(E2EFixture.Chromium, ai: true);
        await other.GoAsync($"/food/barcode?date={Today}&meal=Lunch&code={code}");
        var page = await other.Page.Locator("main").InnerTextAsync();
        page.Should().Contain("Айрян").And.Contain("Added by another user").And.NotContain(phone.Email);
        phone.ShouldHaveNoErrors();
        other.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task A_barcode_in_the_label_photo_fills_the_barcode_field()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium, ai: true);
        await phone.GoAsync(Manual);

        await PickAsync(phone, "label-with-barcode.jpg");
        await FilledAsync(phone);

        (await phone.Page.InputValueAsync("#m-barcode")).Should().Be("5901234123457");
        (await phone.Page.Locator("[data-label-form] .list[data-share]").IsVisibleAsync()).Should().BeTrue();
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task A_file_the_browser_cannot_open_leaves_the_form_alone()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium, ai: true);
        await phone.GoAsync(Manual);
        await phone.Page.FillAsync("#m-kcal", "123");

        await PickAsync(phone, "not-an-image.jpg");

        await phone.Page.Locator("#toast", new() { HasText = "Couldn't read that picture" }).WaitForAsync();
        (await phone.Page.InputValueAsync("#m-kcal")).Should().Be("123");
        (await phone.Page.Locator("[data-label] .thinking").IsVisibleAsync()).Should().BeFalse();
        phone.Requests.Should().NotContain(r => r.StartsWith("POST /food/label"));
    }

    [Fact]
    public async Task Offline_the_photo_button_is_disabled()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium, ai: true);
        await phone.GoAsync(Manual);

        await phone.Context.SetOfflineAsync(true);
        await phone.Page.Locator("[data-label-photo]:disabled").WaitForAsync(new() { State = WaitForSelectorState.Attached });
        (await phone.Page.Locator("[data-label-button]").GetAttributeAsync("title")).Should().Be("Needs a connection");

        await phone.Context.SetOfflineAsync(false);
        await phone.Page.Locator("[data-label-photo]:enabled").WaitForAsync(new() { State = WaitForSelectorState.Attached });
    }

    [Fact]
    public async Task A_failed_read_shows_the_message_and_keeps_what_was_typed()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium, ai: true);
        await phone.GoAsync(Manual);
        await phone.Page.FillAsync("#m-name", "no label");
        await phone.Page.FillAsync("#m-kcal", "123");
        await phone.Page.FillAsync("#m-grams", "80");

        await PickAsync(phone, "label.jpg");

        await phone.Page.Locator("#toast", new() { HasText = "Couldn't find a nutrition table in that photo." }).WaitForAsync();
        (await phone.Page.InputValueAsync("#m-kcal")).Should().Be("123");
        (await phone.Page.InputValueAsync("#m-grams")).Should().Be("80");
        (await phone.Page.InputValueAsync("#m-name")).Should().Be("no label");
    }

    [Fact]
    public async Task Three_photos_near_2_MB_each_get_through_Kestrels_request_limit()
    {
        // Program.cs caps request bodies at 1 MB in Kestrel; /food/label raises it to 7 MB (SPEC 9).
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium, ai: true);
        await phone.GoAsync(Manual);

        var status = await phone.Page.EvaluateAsync<int>("""
            async encoded => {
              const jpeg = Uint8Array.from(atob(encoded), c => c.charCodeAt(0));
              const data = new FormData();
              for (let i = 0; i < 3; i++) {
                const bytes = new Uint8Array(1_950_000);
                bytes.set(jpeg.subarray(0, 2));
                bytes.fill(0xff, 2);
                bytes.set(jpeg.subarray(2), bytes.length - jpeg.length + 2);
                data.append("photo", new Blob([bytes], { type: "image/jpeg" }), `label${i}.jpg`);
                data.append("width", "2000");
                data.append("height", "1500");
              }
              for (const [k, v] of [["date", document.querySelector("[name=date]").value], ["meal", "Lunch"], ["barcodeField", "true"]]) data.set(k, v);
              const r = await fetch("/food/label", { method: "POST", body: data, headers: { "RequestVerificationToken": window.gymToken(), "HX-Request": "true" } });
              return r.status;
            }
            """, Convert.ToBase64String(Plate.Web.Tests.UploadFixtures.Read("clean.jpg")));

        status.Should().Be(200);
    }

    private static ILocator Panel(Phone phone, string scope = "[data-label-form]") => phone.Page.Locator($"{scope} [data-label-panel]");

    private static Task PickIntoSlotAsync(Phone phone, int slot, string file = "label.jpg", string scope = "[data-label-form]") =>
        phone.Page.Locator($"{scope} [data-label-slot-index=\"{slot}\"] [data-label-slot-photo]").SetInputFilesAsync(Fixture(file));

    private static Task ThumbAsync(Phone phone, int slot, string scope = "[data-label-form]") =>
        phone.Page.Locator($"{scope} [data-label-slot-index=\"{slot}\"] [data-label-thumb] img").WaitForAsync();

    /// <summary>Reads label.jpg alone on the Label tab, which fills the form that offers "Add more photos".</summary>
    private static async Task ReadOneAsync(Phone phone)
    {
        await phone.GoAsync(Manual);
        await PickAsync(phone, "label.jpg");
        await FilledAsync(phone);
    }

    private static Task MoreAsync(Phone phone, string scope = "[data-label-form]") =>
        phone.Page.Locator($"{scope} [data-label-more]").TapAsync();

    private static Task<int> ThumbsAsync(Phone phone, string scope = "[data-label-form]") =>
        phone.Page.Locator($"{scope} [data-label-thumb] img").CountAsync();

    [Fact]
    public async Task A_second_photo_is_read_with_the_first_and_replaces_what_the_first_filled_in()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium, ai: true);
        await ReadOneAsync(phone);
        (await phone.Page.InputValueAsync("#m-name")).Should().Be("Айрян");
        (await phone.Page.InputValueAsync("#m-serving")).Should().BeEmpty();
        (await phone.Page.InputValueAsync("#m-category")).Should().Be("DairyAndEggs", "the photo fills an empty choice");
        await MoreAsync(phone);
        await phone.Page.Locator("[data-label-form] .info-btn[aria-label='About more photos']").TapAsync();
        await Panel(phone).Locator(".info-popover.is-open", new() { HasTextString = "Add the front or another side" }).WaitForAsync();

        await PickIntoSlotAsync(phone, 1);
        await ThumbAsync(phone, 1);
        await phone.Page.Locator("[data-label-form] [data-label-read]").TapAsync();
        // The stub gives the brand and a serving only for more than one photo, and the name from the first read is
        // not sent back as if typed.
        await phone.Page.WaitForFunctionAsync("() => document.querySelector('#m-name')?.value === 'Айрян Верея'");

        (await phone.Page.InputValueAsync("#m-serving")).Should().Be("250");
        (await phone.Page.InputValueAsync("#m-category")).Should().Be("Drinks", "the first photo's category wasn't a choice");
        (await Panel(phone).IsVisibleAsync()).Should().BeFalse("a read closes the slots");
        await MoreAsync(phone);
        await ThumbAsync(phone, 1);
        (await ThumbsAsync(phone)).Should().Be(2, "both photos stay for another try");
        await phone.Page.Locator("[data-label-form] [data-label-less]").TapAsync();
        await phone.NavigateByAsync(() => phone.Page.Locator("[data-label-form] button[type=submit]").TapAsync());
        new Uri(phone.Page.Url).AbsolutePath.Should().Be("/food");
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task A_failed_read_keeps_the_slots_filled()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium, ai: true);
        await ReadOneAsync(phone);
        // The stub reads no table when the name sent is "no label".
        await phone.Page.FillAsync("#m-name", "no label");
        await MoreAsync(phone);
        await PickIntoSlotAsync(phone, 1);
        await ThumbAsync(phone, 1);

        await phone.Page.Locator("[data-label-form] [data-label-read]").TapAsync();
        await phone.Page.Locator("#toast", new() { HasText = "Couldn't find a nutrition table in that photo." }).WaitForAsync();

        (await ThumbsAsync(phone)).Should().Be(2);
        (await phone.Page.Locator("[data-label-form] [data-label-read]").IsEnabledAsync()).Should().BeTrue();
        (await phone.Page.InputValueAsync("#m-name")).Should().Be("no label");
    }

    [Fact]
    public async Task Bare_separator_cannot_be_saved_as_protein()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        await phone.GoAsync("/food/add?meal=Lunch&tab=manual");
        var page = phone.Page;
        await page.FillAsync("#m-name", "Audit decimal");
        await page.FillAsync("#m-kcal", "100");
        await page.FillAsync("#m-protein", ".");
        await page.FillAsync("#m-carbs", "25");
        await page.FillAsync("#m-fat", "0");
        await page.FillAsync("#m-grams", "100");
        (await page.Locator("#m-protein").EvaluateAsync<bool>("e => e.checkValidity()")).Should().BeFalse();
        await page.Locator("form[action='/food/items']").EvaluateAsync("f => f.noValidate = true");
        await phone.NavigateByAsync(() => page.Locator("form[action='/food/items'] button[type=submit]").First.TapAsync());
        await using var db = app.Db.CreateContext(null);
        (await db.FoodLog.IgnoreQueryFilters().AnyAsync(e => e.Description == "Audit decimal")).Should().BeFalse();
        (await page.Locator("#m-protein").InputValueAsync()).Should().Be(".");
    }

    [Fact]
    public async Task Rejected_portion_preserves_the_manual_form()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        await phone.GoAsync("/food/add?meal=Lunch&tab=manual");
        var page = phone.Page;
        await page.FillAsync("#m-name", "Audit portion");
        await page.FillAsync("#m-barcode", "4006381333931");
        await page.SelectOptionAsync("#m-category", "Fruit");
        await page.Locator("input[name=share][type=checkbox]").UncheckAsync();
        await page.FillAsync("#m-kcal", "100");
        await page.FillAsync("#m-protein", "0");
        await page.FillAsync("#m-carbs", "25");
        await page.FillAsync("#m-fat", "0");
        await page.FillAsync("#m-grams", "3001");
        (await page.Locator("#m-grams").EvaluateAsync<bool>("e => e.checkValidity()")).Should().BeFalse();
        await page.Locator("form[action='/food/items']").EvaluateAsync("f => f.noValidate = true");
        await phone.NavigateByAsync(() => page.Locator("form[action='/food/items'] button[type=submit]").First.TapAsync());
        (await page.Locator("#m-name").InputValueAsync()).Should().Be("Audit portion");
        (await page.Locator("#m-grams").InputValueAsync()).Should().Be("3001");
        (await page.Locator("#m-grams").GetAttributeAsync("aria-invalid")).Should().Be("true");
        (await page.Locator("#m-barcode").InputValueAsync()).Should().Be("4006381333931");
        (await page.Locator("#m-category").InputValueAsync()).Should().Be("Fruit");
        (await page.Locator("input[name=share][type=checkbox]").IsCheckedAsync()).Should().BeFalse();
    }
}
