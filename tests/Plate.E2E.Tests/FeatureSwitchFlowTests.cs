using Plate.Core.Domain;
using FluentAssertions;

namespace Plate.E2E.Tests;

public class FeatureSwitchFlowTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    [Theory]
    [MemberData(nameof(PhoneLayouts.Cases), MemberType = typeof(PhoneLayouts))]
    public async Task Changing_effort_applies_to_the_current_workout(string browser, int width, bool bulgarian, Theme theme)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, width: width);
        await phone.SetLayoutAsync(app, bulgarian, theme);
        var template = await phone.CreateTemplateAsync(app, "Upper", "Bench press");
        var session = await phone.StartSessionAsync(template);
        foreach (var enabled in new[] { true, false })
        {
            await phone.GoAsync("/settings/features");
            (await phone.Page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth")).Should().BeTrue();
            foreach (var key in new[] { "Workouts", "WeeklySummary", "DayNotes" })
            {
                var field = phone.Page.Locator($"#feature-{key}");
                await field.SetCheckedAsync(!enabled);
                await phone.Page.Locator($"form.is-saved:has(#feature-{key})").WaitForAsync();
            }
            await phone.Page.Locator("#feature-RateSets").SetCheckedAsync(enabled);
            await phone.Page.Locator("form.is-saved:has(#feature-RateSets)").WaitForAsync();
            await phone.GoAsync("/settings/training");
            (await phone.Page.Locator("[name=trackRpe]").IsCheckedAsync()).Should().Be(enabled);
            await phone.GoAsync($"/train/sessions/{session}");
            (await phone.Page.Locator("select[name=rpe]").CountAsync() > 0).Should().Be(enabled);
        }
        phone.ShouldHaveNoErrors();
    }
}
