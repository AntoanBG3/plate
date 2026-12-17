using FluentAssertions;
using Plate.Core.Domain;
using Plate.Core.Time;

namespace Plate.E2E.Tests;

/// <summary>
/// Voice input on the Type tab (SPEC 6.7) in a real browser: Chromium's fake microphone records, voice.js turns the
/// recording into WAV, and the server accepts it before the stub transcriber answers. Chromium only: WebKit has no fake
/// microphone.
/// </summary>
public class VoiceInputTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    [Fact]
    public async Task Dictated_words_are_added_to_the_text_box_on_a_line_of_their_own()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium, ai: true);
        var today = UserClock.Today(DateTimeOffset.UtcNow, UserProfile.DefaultTimeZoneId).ToString("yyyy-MM-dd");
        await phone.GoAsync($"/food/add?date={today}&meal=Lunch");
        await phone.Page.FillAsync("#text", "150 g rice");

        var mic = phone.Page.Locator("[data-voice-toggle]");
        await mic.TapAsync();
        await phone.Page.Locator("[data-voice-toggle].is-recording").WaitForAsync();
        (await mic.GetAttributeAsync("aria-label")).Should().Be("Stop dictation");
        (await phone.Page.Locator("[data-voice-status]").InnerTextAsync()).Should().Contain("isn't kept");
        // The time on the button reaches 0:02, so the recording is long enough to keep.
        await phone.Page.Locator("[data-voice-time]", new() { HasText = "0:02" }).WaitForAsync();
        await mic.TapAsync();

        await phone.Page.WaitForFunctionAsync("() => document.querySelector('#text').value.includes('chicken')");
        (await phone.Page.InputValueAsync("#text")).Should().MatchRegex(@"^150 g rice\n200 g chicken breast \([23] s\)$");
        (await mic.GetAttributeAsync("aria-pressed")).Should().Be("false");
        phone.Responses.Should().Contain(r => r.StartsWith("200 /food/transcribe", StringComparison.Ordinal));
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task Without_voice_input_there_is_no_microphone()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        await phone.GoAsync("/food/add?meal=Lunch");

        (await phone.Page.Locator("[data-voice-toggle]").CountAsync()).Should().Be(0);
    }
}
