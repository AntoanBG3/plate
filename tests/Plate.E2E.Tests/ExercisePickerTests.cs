using FluentAssertions;

namespace Plate.E2E.Tests;

/// <summary>The exercise picker and custom exercises (SPEC 7, Phase 11).</summary>
public class ExercisePickerTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    [Fact]
    public async Task Several_exercises_are_added_at_once_in_the_order_tapped()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        var template = await phone.CreateTemplateAsync(app, "Upper", "Bench press");
        await phone.GoAsync($"/train/templates/{template}/add-exercise");

        var bench = phone.Page.Locator("[data-filter-item]").Filter(new() { HasText = "Bench press" }).First;
        (await bench.Locator("[data-added]").CountAsync()).Should().Be(1, "exercises already in the template are marked");

        await phone.Page.Locator("[data-filter-item]").Filter(new() { HasText = "Barbell row" }).First.TapAsync();
        await phone.Page.Locator("[data-filter-item]").Filter(new() { HasText = "Overhead press" }).First.TapAsync();
        await phone.Page.Locator("[data-filter-item]").Filter(new() { HasText = "Dip" }).First.TapAsync();
        await phone.Page.Locator("[data-filter-item]").Filter(new() { HasText = "Overhead press" }).First.TapAsync(); // changed my mind
        (await phone.Page.Locator("[data-pick-submit]").TextContentAsync())!.Trim().Should().Be("Add 2");

        await phone.NavigateByAsync(() => phone.Page.Locator("[data-pick-submit]").TapAsync());
        phone.Page.Url.Should().EndWith($"/train/templates/{template}");
        var names = (await phone.Page.Locator(".exercise .ex-name").AllTextContentsAsync()).Select(n => n.Trim());
        names.Should().Equal("Bench press", "Barbell row", "Dip");
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task A_search_with_no_match_creates_the_exercise_and_adds_it()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        var template = await phone.CreateTemplateAsync(app, "Upper", "Bench press");
        await phone.GoAsync($"/train/templates/{template}/add-exercise");

        await phone.Page.Locator("input[data-filter]").FillAsync("Landmine press");
        await phone.NavigateByAsync(() => phone.Page.Locator("[data-create-exercise]").TapAsync());
        (await phone.Page.Locator("input[name=name]").InputValueAsync()).Should().Be("Landmine press");
        await phone.Page.Locator("select[name=primaryMuscle]").SelectOptionAsync("Shoulders");
        await phone.Page.Locator("select[name=equipment]").SelectOptionAsync("Barbell");
        await phone.NavigateByAsync(() => phone.Page.Locator("form[action^='/settings/exercises'] button[type=submit]").TapAsync());

        phone.Page.Url.Should().EndWith($"/train/templates/{template}");
        (await phone.Page.Locator(".exercise .ex-name").AllTextContentsAsync()).Select(n => n.Trim()).Should().Contain("Landmine press");
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task The_list_is_narrowed_by_muscle_equipment_and_text_together()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        var template = await phone.CreateTemplateAsync(app, "Upper", "Bench press");
        await phone.GoAsync($"/train/templates/{template}/add-exercise");
        var rows = phone.Page.Locator("[data-filter-item]:visible");
        var all = await rows.CountAsync();
        var muscle = phone.Page.Locator("[data-filter-by=muscle]");
        var equipment = phone.Page.Locator("[data-filter-by=equipment]");

        await muscle.SelectOptionAsync("Back");
        (await phone.Page.Locator("[data-filter-group]:visible").CountAsync()).Should().Be(1);
        var back = await rows.CountAsync();
        back.Should().BeInRange(2, all - 1);
        await equipment.SelectOptionAsync("Barbell");
        var barbellBack = (await rows.Locator(".row-title").AllTextContentsAsync()).Select(n => n.Trim()).ToList();
        barbellBack.Should().Contain("Barbell row").And.NotContain("Lat pulldown").And.NotContain("Bench press");
        barbellBack.Count.Should().BeLessThan(back);

        await phone.Page.Locator("input[data-filter]").FillAsync("row");
        (await rows.Locator(".row-title").AllTextContentsAsync()).Select(n => n.Trim()).Should().Contain("Barbell row").And.OnlyContain(n => n.Contains("row", StringComparison.OrdinalIgnoreCase));
        await muscle.SelectOptionAsync("Calves");
        (await rows.CountAsync()).Should().Be(0);
        (await phone.Page.Locator("[data-filter-empty]").IsVisibleAsync()).Should().BeTrue();

        await muscle.SelectOptionAsync("");
        await equipment.SelectOptionAsync("");
        await phone.Page.Locator("input[data-filter]").FillAsync("");
        (await rows.CountAsync()).Should().Be(all);
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task Custom_exercises_are_changed_and_deleted_in_settings()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        await phone.GoAsync("/settings");
        await phone.NavigateByAsync(() => phone.Page.Locator("a[href='/settings/exercises']").TapAsync());
        await phone.NavigateByAsync(() => phone.Page.Locator("a[href^='/settings/exercises/new']").TapAsync());
        await phone.Page.Locator("input[name=name]").FillAsync("Sled push");
        await phone.Page.Locator("select[name=primaryMuscle]").SelectOptionAsync("Quads");
        await phone.Page.Locator("select[name=equipment]").SelectOptionAsync("Other");
        await phone.NavigateByAsync(() => phone.Page.Locator("form[action^='/settings/exercises'] button[type=submit]").TapAsync());

        await phone.NavigateByAsync(() => phone.Page.Locator("a.row-link").Filter(new() { HasText = "Sled push" }).TapAsync());
        await phone.Page.Locator("input[name=name]").FillAsync("Sled push, heavy");
        await phone.Page.Locator("select[name=primaryMuscle]").SelectOptionAsync("Glutes");
        await phone.NavigateByAsync(() => phone.Page.Locator("form[action^='/settings/exercises'] button.btn-primary").TapAsync());
        (await phone.Page.Locator("a.row-link").Filter(new() { HasText = "Sled push, heavy" }).Locator(".row-sub").TextContentAsync()).Should().Be("Strength · Glutes · Other");

        await phone.NavigateByAsync(() => phone.Page.Locator("a.row-link").Filter(new() { HasText = "Sled push, heavy" }).TapAsync());
        await phone.Page.Locator("form[action$='/delete'] button").TapAsync();
        await phone.NavigateByAsync(() => phone.Page.Locator("#confirm-sheet [data-confirm-yes]").TapAsync());
        (await phone.Page.Locator("a.row-link").Filter(new() { HasText = "Sled push" }).CountAsync()).Should().Be(0);
        phone.ShouldHaveNoErrors();
    }
}
