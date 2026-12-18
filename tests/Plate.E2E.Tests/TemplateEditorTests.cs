using FluentAssertions;
using Microsoft.Playwright;

namespace Plate.E2E.Tests;

/// <summary>The template editor saves each field on change, with errors next to the field (SPEC 7, Phase 11).</summary>
public class TemplateEditorTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    private static ILocator Card(IPage page, int n = 0) => page.Locator(".exercise").Nth(n);

    [Fact]
    public async Task A_changed_field_saves_without_a_button()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        var template = await phone.CreateTemplateAsync(app, "Upper", "Bench press");
        await phone.GoAsync($"/train/templates/{template}");
        (await Card(phone.Page).GetByText("Save changes").CountAsync()).Should().Be(0);

        await Card(phone.Page).Locator("input[name=workingSets]").FillAsync("4");
        await phone.Page.Locator(".large-title").TapAsync();
        await Card(phone.Page).Locator("form.is-saved").WaitForAsync(new() { Timeout = 5000 });

        await phone.GoAsync($"/train/templates/{template}");
        (await Card(phone.Page).Locator("input[name=workingSets]").InputValueAsync()).Should().Be("4");
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task Renaming_saves_on_change_and_updates_the_titles()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        var template = await phone.CreateTemplateAsync(app, "Upper", "Bench press");
        await phone.GoAsync($"/train/templates/{template}");

        await phone.Page.Locator("#name").FillAsync("Upper B");
        await phone.Page.Locator(".large-title").TapAsync();
        await phone.Page.Locator("form.is-saved #name").WaitForAsync(new() { Timeout = 5000 });
        (await phone.Page.Locator(".large-title").TextContentAsync()).Should().Be("Upper B");

        await phone.GoAsync($"/train/templates/{template}");
        (await phone.Page.Locator("#name").InputValueAsync()).Should().Be("Upper B");
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task A_field_still_being_typed_is_saved_when_leaving()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        var template = await phone.CreateTemplateAsync(app, "Upper", "Bench press");
        await phone.GoAsync($"/train/templates/{template}");

        await Card(phone.Page).Locator("input[name=restSeconds]").FillAsync("90");
        await phone.NavigateByAsync(() => phone.TapAsync(".topbar-back"));
        await phone.GoAsync($"/train/templates/{template}");
        (await Card(phone.Page).Locator("input[name=restSeconds]").InputValueAsync()).Should().Be("90");
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task An_invalid_rep_range_is_explained_on_the_card_and_keeps_what_was_typed()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        var template = await phone.CreateTemplateAsync(app, "Upper", "Bench press");
        await phone.GoAsync($"/train/templates/{template}");

        await Card(phone.Page).Locator("input[name=repMin]").FillAsync("12");
        await Card(phone.Page).Locator("input[name=repMax]").FillAsync("8");
        await phone.Page.Locator(".large-title").TapAsync();
        var error = Card(phone.Page).Locator(".field-error");
        await error.WaitForAsync(new() { Timeout = 5000 });
        (await error.TextContentAsync()).Should().Contain("Rep range");
        (await Card(phone.Page).Locator("input[name=repMin]").InputValueAsync()).Should().Be("12");
        (await Card(phone.Page).Locator("input[name=repMax]").InputValueAsync()).Should().Be("8");
        (await phone.Page.Locator("#main > .banner.is-error").CountAsync()).Should().Be(0, "the error belongs to the card, not the page top");

        await phone.GoAsync($"/train/templates/{template}");
        (await Card(phone.Page).Locator("input[name=repMin]").InputValueAsync()).Should().Be("8", "nothing invalid was saved");
        phone.Errors.Should().OnlyContain(error => error.Contains("status of 400", StringComparison.Ordinal)
            || error.StartsWith("Response Status Error Code 400 from /train/templates/exercises/", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task Minimum_and_maximum_reps_have_their_own_rows_and_edit_by_tapping(string browser)
    {
        await using var phone = await app.SignedInPhoneAsync(browser);
        var template = await phone.CreateTemplateAsync(app, "Upper", "Bench press");
        await phone.GoAsync($"/train/templates/{template}");

        var min = Card(phone.Page).Locator("input[name=repMin]");
        var max = Card(phone.Page).Locator("input[name=repMax]");
        var minBox = await Phone.BoxAsync(min);
        var maxBox = await Phone.BoxAsync(max);

        minBox.Width.Should().BeGreaterThanOrEqualTo(44, "minimum reps needs a full-sized tap target");
        minBox.Height.Should().BeGreaterThanOrEqualTo(44);
        maxBox.Width.Should().BeGreaterThanOrEqualTo(44, "maximum reps needs a full-sized tap target");
        maxBox.Height.Should().BeGreaterThanOrEqualTo(44);
        maxBox.Y.Should().BeGreaterThan(minBox.Y, "minimum and maximum reps sit on their own rows");

        await phone.Page.Touchscreen.TapAsync(minBox.X + minBox.Width - 2, minBox.Y + minBox.Height / 2);
        await phone.Page.Keyboard.PressAsync("Backspace");
        await phone.Page.Keyboard.TypeAsync("6");

        await phone.Page.Touchscreen.TapAsync(maxBox.X + maxBox.Width - 2, maxBox.Y + maxBox.Height / 2);
        await phone.Page.Keyboard.PressAsync("Backspace");
        await phone.Page.Keyboard.PressAsync("Backspace");
        await phone.Page.Keyboard.TypeAsync("10");

        await phone.Page.Locator(".large-title").TapAsync();
        await Card(phone.Page).Locator("form.is-saved").WaitForAsync(new() { Timeout = 5000 });

        await phone.GoAsync($"/train/templates/{template}");
        (await Card(phone.Page).Locator("input[name=repMin]").InputValueAsync()).Should().Be("6");
        (await Card(phone.Page).Locator("input[name=repMax]").InputValueAsync()).Should().Be("10");
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task A_template_can_be_archived_from_the_templates_list_menu()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        await phone.CreateTemplateAsync(app, "Arms 1", "Bench press");
        var chest = await phone.CreateTemplateAsync(app, "Chest", "Bench press");
        await phone.GoAsync("/train/templates");

        var chestRow = phone.Page.Locator(".list .row", new() { HasText = "Chest" });
        await chestRow.Locator("[data-menu-trigger]").TapAsync();
        await chestRow.Locator(".menu.is-open").WaitForAsync();

        await chestRow.Locator($"form[action='/train/templates/{chest}/archive'] button[type=submit]").TapAsync();
        var sheet = phone.Page.Locator("#confirm-sheet");
        await sheet.Locator(".sheet-panel").WaitForAsync();
        (await phone.Page.Locator(".menu.is-open").CountAsync()).Should().Be(0, "opening the confirmation closes the menu");
        (await sheet.Locator("[data-confirm-text]").TextContentAsync()).Should().Contain("Past workouts keep their history.");

        await sheet.Locator("[data-sheet-close]").TapAsync();
        await sheet.WaitForAsync(new() { State = WaitForSelectorState.Hidden });
        (await chestRow.CountAsync()).Should().Be(1, "cancelling leaves the template in place");

        await chestRow.Locator("[data-menu-trigger]").TapAsync();
        await chestRow.Locator($"form[action='/train/templates/{chest}/archive'] button[type=submit]").TapAsync();
        await sheet.Locator(".sheet-panel").WaitForAsync();
        await phone.NavigateByAsync(() => sheet.Locator("[data-confirm-yes]").TapAsync(), "/train/templates");

        (await phone.Page.Locator(".list .row", new() { HasText = "Chest" }).CountAsync()).Should().Be(0);
        (await phone.Page.Locator(".list .row", new() { HasText = "Arms 1" }).CountAsync()).Should().Be(1);
        phone.ShouldHaveNoErrors();
    }
}
