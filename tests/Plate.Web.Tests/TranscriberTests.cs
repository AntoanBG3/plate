using System.Net;
using FluentAssertions;
using Plate.Core.Speech;
using Plate.Core.Text;
using Plate.Web.Features;
using Plate.Web.Integrations;
using Plate.Web.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Plate.Web.Tests;

/// <summary>OpenRouter's speech-to-text list as the voice input picker reads it (SPEC 6.7, 12).</summary>
public class TranscriptionCatalogTests
{
    private static async Task<IReadOnlyList<OpenRouterModel>> ListAsync() =>
        (await new StubOpenRouter().Catalog().ListTranscribersAsync(default))!;

    [Fact]
    public async Task Only_speech_to_text_models_that_answer_at_once_are_listed_by_provider()
    {
        var models = await ListAsync();

        models.Select(m => m.Id).Should().Equal(
            "elevenlabs/scribe-v2", "fish-audio/transcribe-2-pro:free", "microsoft/mai-transcribe-2.5", "openai/gpt-4o-mini-transcribe");
        models.Select(m => m.Provider).Should().Equal("ElevenLabs", "Fish Audio", "Microsoft AI", "OpenAI");
        models.Should().OnlyContain(m => m.Created != null && m.Efforts == null && !m.SupportsTemperature);
    }

    [Fact]
    public async Task Prices_per_second_and_per_hour_become_per_minute_and_token_prices_stay_per_million()
    {
        var models = (await ListAsync()).ToDictionary(m => m.Id);

        models["microsoft/mai-transcribe-2.5"].Price.Should().Be(new LocalText("${0} per minute of audio", "0.0017"));
        models["elevenlabs/scribe-v2"].Price.Should().Be(new LocalText("${0} per minute of audio", "0.0037"));
        models["fish-audio/transcribe-2-pro:free"].Price.Should().Be(new LocalText("Free"));
        models["openai/gpt-4o-mini-transcribe"].AudioPerMinute.Should().BeNull();
        models["openai/gpt-4o-mini-transcribe"].Price.Should().Be(new LocalText("${0} in, ${1} out per million tokens", "1.25", "5.00"));
    }

    [Fact]
    public void A_chat_model_keeps_its_token_price() =>
        new OpenRouterModel("a/b", "A", "B", 0.075m, 0.3m, true, null).Price
            .Should().Be(new LocalText("${0} in, ${1} out per million tokens", "0.075", "0.30"));
}

public class TranscriberSettingsTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static OpenRouterSettings Store(UserScope s, StubOpenRouter? stub = null) =>
        new(s.Db, new FixedCurrentUser(s.UserId), new EphemeralDataProtectionProvider(), Options.Create(new OpenRouterOptions()),
            (stub ?? new StubOpenRouter()).Catalog(), TimeProvider.System, NullLogger<OpenRouterSettings>.Instance);

    private static Task ClearAsync(UserScope s) =>
        s.Db.AppSettings.Where(x => x.Name.StartsWith("OpenRouter:")).ExecuteDeleteAsync();

    [Fact]
    public async Task Voice_input_is_off_until_a_model_is_picked_and_its_picker_lists_every_model_after_off()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        await ClearAsync(s);

        // Off by default, so voice input comes on only once a model was picked and its check heard the sample.
        (await Store(s).GetModelAsync(AiTask.Transcriber, default)).Should().Be(AiTasks.Off);
        (await Store(s).PickerModelsAsync(AiTask.Transcriber, default))!.Select(m => m.Id).Should().Equal(
            AiTasks.Off, "elevenlabs/scribe-v2", "fish-audio/transcribe-2-pro:free", "microsoft/mai-transcribe-2.5", "openai/gpt-4o-mini-transcribe");
    }

    [Fact]
    public async Task Only_speech_to_text_models_or_off_can_be_picked_and_there_is_no_effort()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        try
        {
            var refused = await Store(s).Invoking(x => x.SetModelAsync(AiTask.Transcriber, "openai/gpt-x", default)).Should().ThrowAsync<ValidationException>();
            refused.Which.Text.Should().Be(new LocalText("That model can't turn speech into text."));
            await Store(s).Invoking(x => x.SetModelAsync(AiTask.Transcriber, "mistralai/voxtral-mini-transcribe-3-0:batch", default)).Should().ThrowAsync<ValidationException>();

            await Store(s).SetModelAsync(AiTask.Transcriber, "elevenlabs/scribe-v2", default);
            (await Store(s).GetModelAsync(AiTask.Transcriber, default)).Should().Be("elevenlabs/scribe-v2");
            (await Store(s).GetModelAsync(AiTask.Parser, default)).Should().Be(OpenRouterOptions.DefaultModel, "the parser keeps its own model");

            await Store(s).SetModelAsync(AiTask.Transcriber, AiTasks.Off, default);
            (await Store(s).GetModelAsync(AiTask.Transcriber, default)).Should().Be(AiTasks.Off);

            AiTasks.HasEffort(AiTask.Transcriber).Should().BeFalse();
            var noEffort = await Store(s).Invoking(x => x.SetEffortAsync(AiTask.Transcriber, "low", default)).Should().ThrowAsync<ValidationException>();
            noEffort.Which.Text.Should().Be(new LocalText("Voice input has no effort setting."));
        }
        finally
        {
            await ClearAsync(s);
        }
    }

    [Fact]
    public async Task The_microphone_shows_only_with_a_key_and_a_model()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        try
        {
            var store = Store(s);
            var transcriber = new SwitchingTranscriber(store, new ServiceCollectionStub());
            (await transcriber.IsAvailableAsync(default)).Should().BeFalse("there is no key");

            await store.SetKeyAsync("sk-or-v1-test-key-0123456789abcdefWXYZ", default);
            (await transcriber.IsAvailableAsync(default)).Should().BeFalse("no model is picked");

            await store.SetModelAsync(AiTask.Transcriber, "microsoft/mai-transcribe-2.5", default);
            (await transcriber.IsAvailableAsync(default)).Should().BeTrue();

            await store.SetModelAsync(AiTask.Transcriber, AiTasks.Off, default);
            (await transcriber.IsAvailableAsync(default)).Should().BeFalse("voice input is off");
            (await transcriber.TranscribeAsync(new SpeechClip([], TimeSpan.FromSeconds(1)), default))
                .Should().Be(TranscriptionResult.Failed(Dictation.Unavailable, null));
        }
        finally
        {
            await ClearAsync(s);
        }
    }

    /// <summary>No transcriber client: reaching it would mean a call was made while voice input is off.</summary>
    private sealed class ServiceCollectionStub : IServiceProvider
    {
        public object? GetService(Type serviceType) => throw new InvalidOperationException("No call expected.");
    }
}

public class OpenRouterTranscriberTests
{
    private const string Key = "sk-or-v1-test";
    private const string Model = "microsoft/mai-transcribe-2.5";

    private static StubOpenRouter Answering(string text, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status, new System.Text.Json.Nodes.JsonObject { ["text"] = text, ["usage"] = new System.Text.Json.Nodes.JsonObject { ["seconds"] = 3.6, ["cost"] = 0.0001 } }.ToJsonString());

    [Fact]
    public async Task Sends_the_recording_as_base64_wav_without_a_language()
    {
        var stub = Answering("Two hundred grams of chicken breast and one banana.");
        var wav = await OpenRouterTranscriber.SampleAsync(default);

        var result = await stub.Transcriber().TranscribeAsync(wav, Key, Model, default);

        result.Should().Be(new TranscriptionResult("Two hundred grams of chicken breast and one banana.", null, Model));
        stub.SentPath.Should().Be("/api/v1/audio/transcriptions");
        stub.SentKey.Should().Be(Key);
        stub.SentBody!["model"]!.GetValue<string>().Should().Be(Model);
        stub.SentBody["input_audio"]!["format"]!.GetValue<string>().Should().Be("wav");
        Convert.FromBase64String(stub.SentBody["input_audio"]!["data"]!.GetValue<string>()).Should().Equal(wav);
        stub.SentBody.AsObject().Select(p => p.Key).Should().BeEquivalentTo("model", "input_audio");
    }

    [Fact]
    public async Task The_bundled_sample_is_a_recording_the_app_accepts()
    {
        var check = Dictation.Check(await OpenRouterTranscriber.SampleAsync(default));

        check.Error.Should().BeNull();
        check.Clip!.Duration.Should().BeGreaterThan(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task The_transcript_is_tidied_and_silence_means_nothing_was_heard()
    {
        (await Answering("  две яйца\n и [music] филия хляб ").Transcriber().TranscribeAsync([1], Key, Model, default)).Text
            .Should().Be("две яйца и филия хляб");
        (await Answering("[BLANK_AUDIO]").Transcriber().TranscribeAsync([1], Key, Model, default))
            .Should().Be(TranscriptionResult.Failed(Dictation.TooShort, Model));
    }

    [Theory]
    [InlineData("""{"error":{"message":"Provider returned error","code":502}}""")]
    [InlineData("""["unexpected"]""")]
    [InlineData("<html>Bad gateway</html>")]
    public async Task An_answer_without_a_transcript_is_a_failure_not_silence(string body)
    {
        var stub = new StubOpenRouter(HttpStatusCode.OK, body);

        (await stub.Transcriber().TranscribeAsync([1], Key, Model, default))
            .Should().Be(TranscriptionResult.Failed(Dictation.Unavailable, Model));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, 1)]
    [InlineData(HttpStatusCode.BadGateway, 2)]
    public async Task A_refusal_fails_at_once_and_a_server_error_is_tried_once_more(HttpStatusCode status, int calls)
    {
        var stub = Answering("unused", status);

        var result = await stub.Transcriber().TranscribeAsync([1], Key, Model, default);

        result.Should().Be(TranscriptionResult.Failed(Dictation.Unavailable, Model));
        stub.Calls.Should().Be(calls);
    }

    [Fact]
    public async Task A_server_error_then_an_answer_gives_the_answer()
    {
        var stub = Answering("a banana");
        stub.Statuses.Enqueue(HttpStatusCode.ServiceUnavailable);

        (await stub.Transcriber().TranscribeAsync([1], Key, Model, default)).Text.Should().Be("a banana");
        stub.Calls.Should().Be(2);
    }

    [Fact]
    public async Task A_slow_answer_fails_without_a_retry()
    {
        var stub = Answering("a banana");
        stub.Delay = TimeSpan.FromSeconds(5);
        var transcriber = stub.Transcriber();
        transcriber.AttemptTimeout = TimeSpan.FromMilliseconds(50);

        (await transcriber.TranscribeAsync([1], Key, Model, default)).Error.Should().Be(Dictation.Unavailable);
        stub.Calls.Should().Be(1);
    }

    [Fact]
    public async Task The_check_passes_when_the_sample_is_heard()
    {
        (await Answering("200 g of chicken breast and one Banana.").Transcriber().TestAsync(Key, Model, default)).Should().BeNull();
        (await Answering("two hundred grams of chicken").Transcriber().TestAsync(Key, Model, default))
            .Should().Be(new LocalText("The model misheard the sample recording (heard \"{0}\").", "two hundred grams of chicken"));
    }
}
