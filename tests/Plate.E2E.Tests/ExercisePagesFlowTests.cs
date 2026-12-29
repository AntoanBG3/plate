using FluentAssertions;

namespace Plate.E2E.Tests;

/// <summary>The list of exercises and how each is done (SPEC 7, Train), on a phone in Bulgarian.</summary>
public class ExercisePagesFlowTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    [Theory]
    [InlineData(E2EFixture.WebKit, 320)]
    [InlineData(E2EFixture.Chromium, 390)]
    public async Task An_exercise_is_found_in_the_list_and_opened_from_a_workout(string browser, int width)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, width);
        await phone.WithTargetsAsync(app, bulgarian: true);
        await phone.GoAsync("/train");
        await phone.NavigateByAsync(() => phone.TapAsync("main a[href='/train/exercises']"), "/train/exercises");
        await phone.Page.SelectOptionAsync("[data-filter-by=muscle]", "Calves");
        var shown = phone.Page.Locator("[data-filter-item]:visible");
        (await shown.EvaluateAllAsync<string[]>("rows => [...new Set(rows.map(r => r.dataset.muscle))]")).Should().Equal("Calves");
        await phone.NavigateByAsync(() => shown.First.TapAsync());
        (await phone.Page.InnerTextAsync("[data-description]")).Should().MatchRegex("[а-я]");

        // From a workout in progress, and back to it.
        var template = await phone.CreateTemplateAsync(app, "Push A", "Bench press");
        var session = await phone.StartSessionAsync(template);
        var bench = await app.ExerciseIdAsync("Bench press");
        await phone.Page.Locator(".exercise [data-menu-trigger]").First.TapAsync();
        await phone.NavigateByAsync(() => phone.TapAsync($".exercise [role=menu] a[href^='/train/exercises/{bench}?']"));
        (await phone.Page.InnerTextAsync("[data-description]")).Should().Contain("пейката");
        await phone.NavigateByAsync(() => phone.TapAsync(".topbar-back"), $"/train/sessions/{session}");

        await phone.FitsAsync("/train/exercises", "main .row-link, main .btn");
        await phone.FitsAsync($"/train/exercises/{bench}", "main .row-link");
        phone.ShouldHaveNoErrors();
    }
}
