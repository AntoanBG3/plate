using System.IO.Compression;
using FluentAssertions;
using Microsoft.Playwright;

namespace Plate.E2E.Tests;

/// <summary>The scan button beside the manual form's barcode field (SPEC 7, Phase 15).</summary>
public class BarcodeFieldTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    private static string Today => Plate.Core.Time.UserClock.Today(DateTimeOffset.UtcNow, Plate.Core.Domain.UserProfile.DefaultTimeZoneId).ToString("yyyy-MM-dd");

    private static string Fixture(string name) => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "Fixtures", name));

    /// <summary>A random valid EAN-13, so runs never collide on shared foods.</summary>
    internal static string NewEan()
    {
        var digits = Enumerable.Range(0, 12).Select(i => i == 0 ? Random.Shared.Next(1, 10) : Random.Shared.Next(10)).ToArray();
        var sum = digits.Select((d, i) => i % 2 == 0 ? d : d * 3).Sum();
        return string.Concat(digits) + (10 - sum % 10) % 10;
    }

    /// <summary>Taps the scan button and answers the sheet with a photo of the code, as the "Take a photo instead" fallback does.</summary>
    internal static async Task ScanIntoFieldAsync(Phone phone, string code)
    {
        await phone.Page.Locator("[data-scan-into]").First.TapAsync();
        await phone.Page.Locator("#scanner:not([hidden])").WaitForAsync();
        await phone.Page.Locator("#scanner [data-photo]").SetInputFilesAsync(new FilePayload
        {
            Name = "barcode.png", MimeType = "image/png", Buffer = Ean13Png(code),
        });
        await phone.Page.WaitForFunctionAsync("code => document.querySelector('[data-barcode-input]')?.value === code", code);
    }

    [Fact]
    public async Task The_scan_button_fills_the_manual_forms_barcode_field()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        await phone.GoAsync($"/food/add?date={Today}&meal=Lunch&tab=manual");
        var button = phone.Page.Locator("[data-scan-into]");
        var box = await Phone.BoxAsync(button);
        box.Width.Should().BeGreaterThanOrEqualTo(44);
        box.Height.Should().BeGreaterThanOrEqualTo(44);
        (box.X + box.Width).Should().BeLessThanOrEqualTo(390);
        var code = NewEan();

        await ScanIntoFieldAsync(phone, code);

        new Uri(phone.Page.Url).AbsolutePath.Should().Be("/food/add");
        await phone.Page.Locator("#scanner").WaitForAsync(new() { State = WaitForSelectorState.Hidden });
        (await phone.Page.Locator("form [data-share]").First.IsVisibleAsync()).Should().BeTrue();
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task The_scan_button_works_in_the_form_filled_from_a_label_photo()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium, ai: true);
        await phone.GoAsync($"/food/add?date={Today}&meal=Lunch&tab=manual");
        await phone.Page.Locator("[data-label-form] [data-label-photo]").SetInputFilesAsync(Fixture("label.jpg"));
        await phone.Page.Locator("[data-label-form] .label-read").WaitForAsync();
        var code = NewEan();

        await ScanIntoFieldAsync(phone, code);

        new Uri(phone.Page.Url).AbsolutePath.Should().Be("/food/add");
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task The_share_row_follows_the_barcode_field_without_the_label_model()
    {
        // label.js doesn't load without a label model; the share row must still appear (Review Focus 2).
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        await phone.GoAsync($"/food/add?date={Today}&meal=Lunch&tab=manual");
        (await phone.Page.Locator("form [data-share]").First.IsVisibleAsync()).Should().BeFalse();

        await phone.Page.FillAsync("#m-barcode", NewEan());

        (await phone.Page.Locator("form [data-share]").First.IsVisibleAsync()).Should().BeTrue();

        // The row's text belongs to the switch and not to the info button beside it.
        await phone.Page.Locator("form [data-share] .info-row > span").First.ClickAsync();
        (await phone.Page.Locator("form input.switch[name=share]").IsCheckedAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task A_scanned_code_the_account_already_saved_is_offered_and_yes_opens_it()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        var code = NewEan();
        await phone.GoAsync($"/food/add?date={Today}&meal=Lunch&tab=manual");
        await SaveManualAsync(phone, "Known kefir e2e", code, share: false);

        await phone.GoAsync($"/food/add?date={Today}&meal=Lunch&tab=manual");
        await ScanIntoFieldAsync(phone, code);
        var card = phone.Page.Locator("[data-known-food]");
        await card.WaitForAsync();
        (await card.InnerTextAsync()).Should().Contain("Known kefir e2e").And.Contain("Is this the same food?");

        await phone.NavigateByAsync(() => card.Locator("a", new() { HasText = "Yes, use it" }).TapAsync(), "/food/barcode");
        (await phone.Page.Locator("main").InnerTextAsync()).Should().Contain("Known kefir e2e");
        (await phone.Page.Locator("#grams:focus").CountAsync()).Should().Be(1);
        await phone.Page.Keyboard.TypeAsync("125");
        (await phone.Page.InputValueAsync("#grams")).Should().Be("125");
    }

    [Fact]
    public async Task Rejecting_a_shared_match_unticks_share_and_saves()
    {
        var code = NewEan();
        await using (var other = await app.SignedInPhoneAsync(E2EFixture.Chromium))
        {
            await other.GoAsync($"/food/add?date={Today}&meal=Lunch&tab=manual");
            await SaveManualAsync(other, "Shared boza e2e", code, share: true);
        }

        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        await phone.GoAsync($"/food/add?date={Today}&meal=Lunch&tab=manual");
        await phone.Page.FillAsync("#m-name", "My boza e2e");
        await ScanIntoFieldAsync(phone, code);
        await phone.Page.Locator("[data-known-food]").WaitForAsync();
        (await phone.Page.Locator("[data-known-food]").InnerTextAsync()).Should().Contain("Added by another user");

        await phone.Page.Locator("[data-known-reject]").TapAsync();

        (await phone.Page.Locator("form input.switch[name=share]").IsCheckedAsync()).Should().BeFalse();
        (await phone.Page.InputValueAsync("#m-barcode")).Should().Be(code);
        (await phone.Page.Locator("[data-known]").InnerTextAsync()).Should().Contain("kept for you only");
        await FillNumbersAsync(phone);
        await phone.NavigateByAsync(() => phone.Page.Locator("form[action='/food/items'] button[type=submit]").TapAsync(), "/food");
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task Rejecting_your_own_match_clears_the_barcode()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        var code = NewEan();
        await phone.GoAsync($"/food/add?date={Today}&meal=Lunch&tab=manual");
        await SaveManualAsync(phone, "Own ayran e2e", code, share: false);

        await phone.GoAsync($"/food/add?date={Today}&meal=Lunch&tab=manual");
        await ScanIntoFieldAsync(phone, code);
        await phone.Page.Locator("[data-known-reject]").TapAsync();

        (await phone.Page.InputValueAsync("#m-barcode")).Should().BeEmpty();
        (await phone.Page.Locator("form [data-share]").First.IsVisibleAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task Without_the_barcode_reader_the_scan_buttons_say_so()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        // As if the ponyfill failed to load: it never defines the API.
        await phone.Page.AddInitScriptAsync("Object.defineProperty(window, 'BarcodeDetectionAPI', { get: () => undefined, set: () => {} });");
        const string message = "Barcode scanning isn't available here. Type the digits instead.";

        await phone.GoAsync($"/food/add?date={Today}&meal=Lunch&tab=manual");
        await phone.Page.Locator("[data-scan-into]").TapAsync();
        await phone.Page.Locator("#toast", new() { HasText = message }).WaitForAsync();
        (await phone.Page.Locator("#scanner").IsVisibleAsync()).Should().BeFalse();

        await phone.GoAsync($"/food/add?date={Today}&meal=Lunch&tab=barcode");
        await phone.Page.Locator("[data-start]").TapAsync();
        await phone.Page.Locator("#toast", new() { HasText = message }).WaitForAsync();
        (await phone.Page.Locator("#scanner").IsVisibleAsync()).Should().BeFalse();
    }

    private static async Task FillNumbersAsync(Phone phone)
    {
        await phone.Page.FillAsync("#m-kcal", "60");
        await phone.Page.FillAsync("#m-protein", "3");
        await phone.Page.FillAsync("#m-carbs", "4");
        await phone.Page.FillAsync("#m-fat", "3");
        await phone.Page.FillAsync("#m-grams", "200");
    }

    /// <summary>Saves a manual food with a barcode through the form, as a user would.</summary>
    private static async Task SaveManualAsync(Phone phone, string name, string code, bool share)
    {
        await phone.Page.FillAsync("#m-name", name);
        await phone.Page.FillAsync("#m-barcode", code);
        await FillNumbersAsync(phone);
        await phone.Page.Locator("form input.switch[name=share]").SetCheckedAsync(share);
        await phone.NavigateByAsync(() => phone.Page.Locator("form[action='/food/items'] button[type=submit]").TapAsync());
    }

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task A_photo_of_a_barcode_is_read_and_looked_up(string browser)
    {
        await using var phone = await app.SignedInPhoneAsync(browser);
        await phone.GoAsync("/food");
        await phone.TapAsync("#meal-lunch .fd-add");
        await phone.NavigateByAsync(() => phone.TapAsync("#add-sheet-lunch a[href*='tab=barcode']"));
        (await phone.Page.Locator("#scanner").IsVisibleAsync()).Should().BeTrue();
        const string code = "4006381333931";

        await phone.NavigateByAsync(() => phone.Page.Locator("#scanner [data-photo]").SetInputFilesAsync(new Microsoft.Playwright.FilePayload
        {
            Name = "barcode.png", MimeType = "image/png", Buffer = Ean13Png(code),
        }));

        new Uri(phone.Page.Url).AbsolutePath.Should().Be("/food/barcode");
        phone.Page.Url.Should().Contain($"code={code}").And.Contain("meal=Lunch");
        await phone.Page.GoBackAsync();
        await phone.Page.Locator("#code").WaitForAsync();
        (await phone.Page.Locator("#scanner").IsVisibleAsync()).Should().BeFalse();
        await phone.Page.GoBackAsync();
        await phone.Page.Locator("#meal-lunch").WaitForAsync();
    }

    // An EAN-13 drawn as black bars on white: 4 px per module, quiet zones of 12 modules (GS1 asks for 11 and 7).
    internal static byte[] Ean13Png(string code)
    {
        string[] l = ["0001101", "0011001", "0010011", "0111101", "0100011", "0110001", "0101111", "0111011", "0110111", "0001011"];
        string[] parity = ["LLLLLL", "LLGLGG", "LLGGLG", "LLGGGL", "LGLLGG", "LGGLLG", "LGGGLL", "LGLGLG", "LGLGGL", "LGGLGL"];
        static string Invert(string bits) => new(bits.Select(b => b == '0' ? '1' : '0').ToArray());
        var digits = code.Select(c => c - '0').ToArray();
        var bars = new System.Text.StringBuilder("101");
        for (var i = 1; i <= 6; i++)
        {
            bars.Append(parity[digits[0]][i - 1] == 'L' ? l[digits[i]] : new string(Invert(l[digits[i]]).Reverse().ToArray()));
        }

        bars.Append("01010");
        for (var i = 7; i <= 12; i++)
        {
            bars.Append(Invert(l[digits[i]]));
        }

        bars.Append("101");
        const int module = 4, quiet = 12;
        var modules = bars.ToString();
        return Png((modules.Length + 2 * quiet) * module, 160, (x, _) =>
        {
            var m = x / module - quiet;
            return m >= 0 && m < modules.Length && modules[m] == '1';
        });
    }

    // A PNG made without an image library: RGB rows, each pixel black where dark(x, y), else light grey to white.
    internal static byte[] Png(int width, int height, Func<int, int, bool> dark, byte light = 255)
    {
        static byte[] Chunk(string type, byte[] data)
        {
            var body = System.Text.Encoding.ASCII.GetBytes(type).Concat(data).ToArray();
            var length = BitConverter.GetBytes(data.Length).Reverse();
            var crc = BitConverter.GetBytes(Crc32(body)).Reverse();
            return length.Concat(body).Concat(crc).ToArray();
        }

        static uint Crc32(byte[] bytes)
        {
            var crc = 0xFFFFFFFFu;
            foreach (var b in bytes)
            {
                crc ^= b;
                for (var i = 0; i < 8; i++)
                {
                    crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
                }
            }

            return ~crc;
        }

        var header = new byte[13];
        BitConverter.GetBytes(width).Reverse().ToArray().CopyTo(header, 0);
        BitConverter.GetBytes(height).Reverse().ToArray().CopyTo(header, 4);
        header[8] = 8; // bit depth
        header[9] = 2; // RGB
        var raw = new MemoryStream();
        for (var y = 0; y < height; y++)
        {
            raw.WriteByte(0);
            for (var x = 0; x < width; x++)
            {
                var v = dark(x, y) ? (byte)0 : light;
                raw.WriteByte(v);
                raw.WriteByte(v);
                raw.WriteByte(v);
            }
        }

        var compressed = new MemoryStream();
        using (var z = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            raw.Position = 0;
            raw.CopyTo(z);
        }

        return new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }
            .Concat(Chunk("IHDR", header)).Concat(Chunk("IDAT", compressed.ToArray())).Concat(Chunk("IEND", [])).ToArray();
    }
}
