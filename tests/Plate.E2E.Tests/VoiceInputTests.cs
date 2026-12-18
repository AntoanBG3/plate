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
    public async Task Stop_adds_the_dictated_words_to_the_text_box_on_a_line_of_their_own()
    {
        await using var phone = await OpenTypeTabAsync();
        await phone.Page.FillAsync("#text", "150 g rice");

        await StartRecordingAsync(phone);
        (await phone.Page.Locator("#text").IsHiddenAsync()).Should().BeTrue("the bar takes the text box's place");
        (await phone.Page.Locator("[data-voice-toggle]").IsHiddenAsync()).Should().BeTrue();
        (await phone.Page.Locator(".fa-cta").IsDisabledAsync()).Should().BeTrue("Read it waits while the bar is open");
        (await phone.Page.Locator("[data-voice-status]").InnerTextAsync()).Should().Be("Your voice goes to an AI model through OpenRouter and isn't kept.");
        // The time in the bar reaches 0:02, so the recording is long enough to keep.
        await phone.Page.Locator("[data-voice-time]", new() { HasText = "0:02" }).WaitForAsync();
        // The fake microphone's tone is drawn: the canvas has painted pixels.
        (await phone.Page.EvaluateAsync<bool>("""
            () => {
                const canvas = document.querySelector('[data-voice-wave]');
                const pixels = canvas.getContext('2d').getImageData(0, 0, canvas.width, canvas.height).data;
                return canvas.width > 0 && pixels.some((value, i) => i % 4 === 3 && value > 0);
            }
            """)).Should().BeTrue();
        await phone.Page.Locator("[data-voice-stop]").TapAsync();

        await phone.Page.WaitForFunctionAsync("() => document.querySelector('#text').value.includes('chicken')");
        (await phone.Page.InputValueAsync("#text")).Should().MatchRegex(@"^150 g rice\n200 g chicken breast \([23] s\)$");
        (await phone.Page.Locator("[data-voice-bar]").IsHiddenAsync()).Should().BeTrue();
        (await phone.Page.EvaluateAsync<string>("() => document.activeElement.id")).Should().Be("text");
        (await phone.Page.Locator(".fa-cta").IsEnabledAsync()).Should().BeTrue();
        phone.Page.Url.Should().Contain("/food/add", "stop leaves the words to check before Read it");
        phone.Responses.Should().Contain(r => r.StartsWith("200 /food/transcribe", StringComparison.Ordinal));
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task Cancel_drops_the_recording_and_brings_the_typed_text_back()
    {
        await using var phone = await OpenTypeTabAsync();
        await phone.Page.FillAsync("#text", "150 g rice");

        await StartRecordingAsync(phone);
        await phone.Page.Locator("[data-voice-time]", new() { HasText = "0:01" }).WaitForAsync();
        await phone.Page.Locator("[data-voice-cancel]").TapAsync();

        await phone.Page.Locator("#text").WaitForAsync();
        (await phone.Page.InputValueAsync("#text")).Should().Be("150 g rice");
        (await phone.Page.Locator("[data-voice-bar]").IsHiddenAsync()).Should().BeTrue();
        (await phone.Page.Locator("[data-voice-toggle]").IsEnabledAsync()).Should().BeTrue();
        await phone.Page.WaitForTimeoutAsync(500);
        phone.Responses.Should().NotContain(r => r.Contains("/food/transcribe", StringComparison.Ordinal), "nothing is sent");
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task Send_reads_the_dictated_words_as_Read_it_does()
    {
        await using var phone = await OpenTypeTabAsync();
        await phone.Page.FillAsync("#text", "150 g rice");

        await StartRecordingAsync(phone);
        await phone.Page.Locator("[data-voice-time]", new() { HasText = "0:02" }).WaitForAsync();
        await phone.NavigateByAsync(() => phone.Page.Locator("[data-voice-send]").TapAsync());

        // Check foods, with what was typed and what was said, for the user to review before anything is saved.
        (await phone.Page.Locator(".review-quote").InnerTextAsync()).Should().MatchRegex(@"150 g rice\s+200 g chicken breast \([23] s\)");
        (await phone.Page.Locator(".result").CountAsync()).Should().BeGreaterThan(0);
        phone.Responses.Should().Contain(r => r.StartsWith("200 /food/transcribe", StringComparison.Ordinal));
        phone.ShouldHaveNoErrors();
    }

    private async Task<Phone> OpenTypeTabAsync()
    {
        var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium, ai: true);
        var today = UserClock.Today(DateTimeOffset.UtcNow, UserProfile.DefaultTimeZoneId).ToString("yyyy-MM-dd");
        await phone.GoAsync($"/food/add?date={today}&meal=Lunch");
        return phone;
    }

    private static async Task StartRecordingAsync(Phone phone)
    {
        await phone.Page.Locator("[data-voice-toggle]").TapAsync();
        await phone.Page.Locator("[data-voice-bar]").WaitForAsync();
    }
}
