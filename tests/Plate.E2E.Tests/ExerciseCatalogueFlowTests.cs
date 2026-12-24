using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;

namespace Plate.E2E.Tests;

/// <summary>The exercise catalogue and logging time for cardio and stretching (SPEC 14.12), on a phone.</summary>
public class ExerciseCatalogueFlowTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task Cardio_and_stretching_are_logged_with_their_time_also_offline(string browser)
    {
        await using var phone = await app.SignedInPhoneAsync(browser);
        await phone.WithTargetsAsync(app);
        var template = await phone.CreateTemplateAsync(app, "Run day", "Running", "Hamstring stretch");
        var session = await phone.StartSessionAsync(template);
        ILocator Open(string field) => phone.Page.Locator($".set-row:not(.done):has(input[name={field}])");

        // The planned 20 minutes are a suggestion, so one tap logs them.
        await Open("minutes").Locator(".done-btn").TapAsync();
        await phone.Page.Locator(".set-row.done input[name=minutes]").WaitForAsync(new() { State = WaitForSelectorState.Attached });
        (await phone.Page.InputValueAsync(".set-row.done input[name=minutes]")).Should().Be("20");
        // That was the only planned one, so its card folds and the next opens.
        await Open("seconds").First.Locator("input[name=seconds]").WaitForAsync();

        await phone.Page.Context.SetOfflineAsync(true);
        await Open("seconds").First.Locator("input[name=seconds]").FillAsync("45");
        await Open("seconds").First.Locator(".done-btn").TapAsync();
        var status = phone.Page.Locator("#queue-status");
        await status.WaitForAsync();
        await phone.Page.Context.SetOfflineAsync(false);
        await phone.Page.EvaluateAsync("() => window.dispatchEvent(new Event('online'))");
        await status.WaitForAsync(new() { State = WaitForSelectorState.Hidden });

        await phone.GoAsync($"/train/sessions/{session}");
        (await phone.Page.Locator(".set-row.done").CountAsync()).Should().Be(2);

        // Corrected on the row, with a comma as on a Bulgarian keyboard.
        await phone.Page.Locator(".is-folded", new() { Has = phone.Page.Locator("input[name=minutes]") }).First.TapAsync();
        await phone.Page.FillAsync(".set-row.done input[name=minutes]", "601");
        (await phone.Page.EvalOnSelectorAsync<string>(".set-row.done input[name=minutes]", "field => field.validationMessage")).Should().Be("Enter 600 or less.");
        await phone.Page.FillAsync(".set-row.done input[name=minutes]", "27,5");
        await phone.Page.Keyboard.PressAsync("Tab");
        await phone.Page.Locator(".set-row.done.is-saved").WaitForAsync();
        await using var db = app.Db.CreateContext(await app.UserIdAsync(phone));
        var times = await db.Sets.Where(s => s.SessionExercise.SessionId == session).OrderBy(s => s.SessionExercise.SortOrder).Select(s => s.DurationSeconds).ToListAsync();
        times.Should().Equal(1650, 45);
    }

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task The_catalogue_is_filtered_by_kind_and_an_own_exercise_gets_a_photo(string browser)
    {
        await using var phone = await app.SignedInPhoneAsync(browser);
        await phone.GoAsync("/train");
        await phone.NavigateByAsync(() => phone.TapAsync("main a[href='/train/exercises']"), "/train/exercises");
        await phone.Page.SelectOptionAsync("[data-filter-by=category]", "Stretching");
        var shown = phone.Page.Locator("[data-filter-item]:visible");
        (await shown.EvaluateAllAsync<string[]>("rows => [...new Set(rows.map(r => r.dataset.category))]")).Should().Equal("Stretching");

        await phone.NavigateByAsync(() => shown.First.TapAsync());
        (await phone.Page.InnerTextAsync("[data-description]")).Should().NotBeNullOrWhiteSpace();
        (await phone.Page.GetAttributeAsync("[data-video]", "href")).Should().StartWith("https://www.youtube.com/");

        await phone.GoAsync("/settings/exercises/new");
        (await phone.Page.Locator("[data-effort]").IsVisibleAsync()).Should().BeFalse("only cardio has an effort");
        await phone.Page.SelectOptionAsync("#category", "Cardio");
        (await phone.Page.Locator("[data-effort]").IsVisibleAsync()).Should().BeTrue();
        await phone.Page.FillAsync("#name", "Running");
        await phone.Page.FillAsync("#description", "Push the sled across the hall.");
        await phone.Page.Locator("input[name=photo]").SetInputFilesAsync(
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "Fixtures", "label.jpg")));
        await phone.Page.Locator("[data-photo-preview]").WaitForAsync();
        await phone.Page.Locator("input[name=photo]").SetInputFilesAsync(new FilePayload { Name = "notes.jpg", MimeType = "image/jpeg", Buffer = [1, 2, 3] });
        await phone.Page.GetByText("Couldn't read that picture. Try another photo.").WaitForAsync();
        await phone.Page.Locator("input[name=photo]").SetInputFilesAsync(
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "Fixtures", "label.jpg")));
        await phone.Page.WaitForFunctionAsync("() => !document.querySelector('form[data-module=exercise-photo] button[type=submit]').disabled && document.querySelector('input[name=photo]').files.length === 1");
        // A refused name leaves the form as it was, with the photo.
        await phone.TapAsync("main form[data-module=exercise-photo] button[type=submit]");
        await phone.Page.GetByText("There is already an exercise called Running.").WaitForAsync();
        (await phone.Page.InputValueAsync("#description")).Should().Be("Push the sled across the hall.");
        phone.Errors.Should().ContainSingle().Which.Should().Contain("400"); // the browser notes the refusal
        phone.Errors.Clear();
        await phone.Page.FillAsync("#name", "Sled push");
        await phone.NavigateByAsync(() => phone.TapAsync("main form[data-module=exercise-photo] button[type=submit]"), "/settings/exercises");

        await phone.GoAsync("/train/exercises");
        await phone.NavigateByAsync(() => phone.Page.Locator("[data-filter-item*='Sled push']").TapAsync());
        await phone.Page.WaitForFunctionAsync("() => document.querySelector('.exercise-photo').naturalWidth > 0");
        phone.ShouldHaveNoErrors();
    }

    [Theory]
    [InlineData(E2EFixture.WebKit, 320)]
    [InlineData(E2EFixture.Chromium, 390)]
    public async Task The_pages_fit_a_phone_in_Bulgarian(string browser, int width)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, width);
        await phone.WithTargetsAsync(app, bulgarian: true);
        var template = await phone.CreateTemplateAsync(app, "Кардио", "Running", "Hamstring stretch");
        var session = await phone.StartSessionAsync(template);
        foreach (var path in new[]
        {
            "/train/exercises", $"/train/exercises/{await app.ExerciseIdAsync("Hamstring stretch")}", "/settings/exercises/new",
            $"/train/templates/{template}", $"/train/sessions/{session}",
        })
        {
            await phone.FitsAsync(path, "main .row-link, main .btn, main .field-row");
        }

        phone.ShouldHaveNoErrors();
    }
}
