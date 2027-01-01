using FluentAssertions;

namespace Plate.E2E.Tests;

public class FeatureSwitchFlowTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    [Theory]
    [InlineData(E2EFixture.Chromium, 320, true)]
    [InlineData(E2EFixture.WebKit, 390, false)]
    public async Task Changing_effort_applies_to_the_current_workout(string browser, int width, bool bulgarian)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, width: width);
        await phone.WithTargetsAsync(app, bulgarian: bulgarian);
        var template = await phone.CreateTemplateAsync(app, "Upper", "Bench press");
        var session = await phone.StartSessionAsync(template);
        foreach (var enabled in new[] { true, false })
        {
            await phone.GoAsync("/settings/features");
            await phone.Page.Locator("#feature-RateSets").SetCheckedAsync(enabled);
            await phone.Page.Locator("form.is-saved").WaitForAsync();
            await phone.GoAsync("/settings/training");
            (await phone.Page.Locator("[name=trackRpe]").IsCheckedAsync()).Should().Be(enabled);
            await phone.GoAsync($"/train/sessions/{session}");
            (await phone.Page.Locator("select[name=rpe]").CountAsync() > 0).Should().Be(enabled);
        }
        phone.ShouldHaveNoErrors();
    }
}
