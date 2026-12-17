using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using FluentAssertions;
using Plate.Core.Speech;
using Plate.Core.Text;
using Plate.Web.Integrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Plate.Web.Tests;

/// <summary>Stands in for the voice input model: answers with <see cref="Next"/> and keeps what it was sent.</summary>
public sealed class FakeTranscriber : ISpeechTranscriber
{
    public TranscriptionResult Next { get; set; } = new("200 g пилешко филе и един банан", null, "test/transcriber");
    public bool Available { get; set; } = true;
    public SpeechClip? LastClip { get; private set; }

    public Task<bool> IsAvailableAsync(CancellationToken ct) => Task.FromResult(Available);

    public Task<TranscriptionResult> TranscribeAsync(SpeechClip clip, CancellationToken ct)
    {
        LastClip = clip;
        return Task.FromResult(Next);
    }
}

/// <summary>Voice input on the Type tab (SPEC 6.7): the microphone, /food/transcribe, and nothing kept.</summary>
public class DictationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string TypeTab = "/food/add?date=2026-10-05&meal=Lunch&tab=text";

    private (AppFactory App, FakeTranscriber Transcriber) NewApp()
    {
        var transcriber = new FakeTranscriber();
        return (new AppFactory(fixture, services: s => s.AddScoped<ISpeechTranscriber>(_ => transcriber)), transcriber);
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, string token, byte[]? audio)
    {
        var form = new MultipartFormDataContent();
        if (audio is not null)
        {
            var file = new ByteArrayContent(audio);
            file.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
            form.Add(file, "audio", "dictation.wav");
        }

        var request = new HttpRequestMessage(HttpMethod.Post, "/food/transcribe") { Content = form };
        request.Headers.Add("RequestVerificationToken", token);
        request.Headers.Add("HX-Request", "true");
        return client.SendAsync(request);
    }

    [Fact]
    public async Task The_type_tab_has_a_microphone_only_while_voice_input_is_on()
    {
        var (app, transcriber) = NewApp();
        await using var _ = app;
        var (client, _) = await app.SignedInClientAsync();

        var html = await client.GetStringAsync(TypeTab);
        html.Should().Contain("data-module=\"voice\"").And.Contain("data-voice-toggle").And.Contain("/js/voice.js");
        (await client.GetStringAsync(TypeTab.Replace("tab=text", "tab=search"))).Should().NotContain("data-voice-toggle");

        transcriber.Available = false;
        html = await client.GetStringAsync(TypeTab);
        html.Should().NotContain("data-voice-toggle").And.NotContain("/js/voice.js").And.NotContain("data-module=\"voice\"");
    }

    [Fact]
    public async Task A_failed_read_keeps_the_microphone()
    {
        var (app, _) = NewApp();
        await using var __ = app;
        var (client, _) = await app.SignedInClientAsync();
        var token = await AppFactory.TokenAsync(client, TypeTab);

        var response = await AppFactory.PostAsync(client, "/food/parse", token, new() { ["date"] = "2026-10-05", ["meal"] = "Lunch", ["text"] = "" });

        (await response.Content.ReadAsStringAsync()).Should().Contain("data-voice-toggle");
    }

    [Fact]
    public async Task A_recording_comes_back_as_text_and_reaches_the_model_unchanged()
    {
        var (app, transcriber) = NewApp();
        await using var _ = app;
        var (client, _) = await app.SignedInClientAsync();
        var token = await AppFactory.TokenAsync(client, TypeTab);
        var wav = await OpenRouterTranscriber.SampleAsync(default);

        var response = await SendAsync(client, token, wav);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        JsonNode.Parse(await response.Content.ReadAsStringAsync())!["text"]!.GetValue<string>().Should().Be("200 g пилешко филе и един банан");
        transcriber.LastClip!.Wav.Should().Equal(wav);
        transcriber.LastClip.Duration.Should().BeGreaterThan(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task A_recording_the_app_cant_use_never_reaches_the_model()
    {
        var (app, transcriber) = NewApp();
        await using var _ = app;
        var (client, _) = await app.SignedInClientAsync();
        var token = await AppFactory.TokenAsync(client, TypeTab);

        foreach (var (audio, message) in new (byte[]?, LocalText)[]
                 {
                     (null, Dictation.Unreadable),
                     ("OggS not a wave file"u8.ToArray(), Dictation.Unreadable),
                     (Wav(0.2), Dictation.TooShort),
                     (Wav(62), Dictation.TooLong),
                 })
        {
            var response = await SendAsync(client, token, audio);

            response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await response.Content.ReadAsStringAsync()).Should().Be(message.ToString());
        }

        transcriber.LastClip.Should().BeNull();
    }

    [Fact]
    public async Task The_models_failure_is_said_in_the_users_language()
    {
        var (app, transcriber) = NewApp();
        await using var _ = app;
        var (client, _) = await app.SignedInClientAsync();
        var token = await AppFactory.TokenAsync(client, TypeTab);
        transcriber.Next = TranscriptionResult.Failed(Dictation.TooShort, "test/transcriber");
        var bg = await app.SignedInClientAsync();
        await AppFactory.PostAsync(bg.Client, "/settings/appearance", await AppFactory.TokenAsync(bg.Client, "/settings"),
            new() { ["theme"] = "Dark", ["language"] = "Bulgarian" });

        var english = await SendAsync(client, token, Wav(1));
        var bulgarian = await SendAsync(bg.Client, await AppFactory.TokenAsync(bg.Client, TypeTab), Wav(1));

        (await english.Content.ReadAsStringAsync()).Should().Be("Didn't catch that. Try again.");
        (await bulgarian.Content.ReadAsStringAsync()).Should().Be("Нищо не се чу. Опитай пак.");
    }

    [Fact]
    public async Task Without_voice_input_there_is_no_endpoint()
    {
        var (app, transcriber) = NewApp();
        await using var _ = app;
        var (client, _) = await app.SignedInClientAsync();
        var token = await AppFactory.TokenAsync(client, TypeTab);
        transcriber.Available = false;

        (await SendAsync(client, token, Wav(1))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        transcriber.LastClip.Should().BeNull();
    }

    [Fact]
    public async Task Transcribing_needs_a_signed_in_user_and_the_antiforgery_token()
    {
        var (app, transcriber) = NewApp();
        await using var _ = app;
        var (client, _) = await app.SignedInClientAsync();

        (await SendAsync(client, "not-a-token", Wav(1))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var anonymous = await SendAsync(app.NewClient(), "not-a-token", Wav(1));
        anonymous.StatusCode.Should().BeOneOf(HttpStatusCode.Redirect, HttpStatusCode.Unauthorized, HttpStatusCode.BadRequest);
        transcriber.LastClip.Should().BeNull();
    }

    [Fact]
    public async Task A_body_past_two_megabytes_is_refused()
    {
        var (app, transcriber) = NewApp();
        await using var _ = app;
        var (client, _) = await app.SignedInClientAsync();
        var token = await AppFactory.TokenAsync(client, TypeTab);

        var response = await SendAsync(client, token, new byte[2 * 1024 * 1024 + 1]);

        // Kestrel answers 413; the test server reads the body, so the app's own check answers.
        response.StatusCode.Should().BeOneOf(HttpStatusCode.RequestEntityTooLarge, HttpStatusCode.BadRequest);
        transcriber.LastClip.Should().BeNull();
    }

    [Fact]
    public async Task A_transcription_through_openrouter_is_recorded_with_its_model_and_cost_and_no_audio()
    {
        var stub = new StubOpenRouter(completion: """{"text":"200 g chicken breast","usage":{"seconds":3.6,"input_tokens":0,"output_tokens":0,"cost":0.0001}}""");
        await using var app = new AppFactory(fixture,
            settings: new Dictionary<string, string?> { ["OpenRouter:ApiKey"] = "sk-or-v1-test-0123456789abcdef" },
            services: s =>
            {
                s.AddHttpClient<OpenRouterModels>().ConfigurePrimaryHttpMessageHandler(() => stub);
                s.AddHttpClient<OpenRouterTranscriber>().ConfigurePrimaryHttpMessageHandler(() => stub);
            });
        var (client, email) = await app.SignedInClientAsync();
        var token = await AppFactory.TokenAsync(client, TypeTab);

        var response = await SendAsync(client, token, Wav(1));

        JsonNode.Parse(await response.Content.ReadAsStringAsync())!["text"]!.GetValue<string>().Should().Be("200 g chicken breast");
        stub.SentBody!["model"]!.GetValue<string>().Should().Be(AiTasks.DefaultTranscriberModel);
        await using var db = fixture.CreateContext(null);
        var userId = await db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync();
        var call = await db.AiCalls.IgnoreQueryFilters().SingleAsync(c => c.UserId == userId);
        (call.Task, call.Model, call.Cost, call.Failed).Should().Be(("transcriber", AiTasks.DefaultTranscriberModel, 0.0001m, false));
    }

    /// <summary>A silent recording of <paramref name="seconds"/> as the browser encodes it.</summary>
    private static byte[] Wav(double seconds)
    {
        var data = (int)(seconds * Dictation.SampleRate) * 2;
        var bytes = new byte[44 + data];
        var s = bytes.AsSpan();
        "RIFF"u8.CopyTo(s);
        BitConverter.TryWriteBytes(s[4..], bytes.Length - 8);
        "WAVEfmt "u8.CopyTo(s[8..]);
        BitConverter.TryWriteBytes(s[16..], 16);
        BitConverter.TryWriteBytes(s[20..], (short)1);
        BitConverter.TryWriteBytes(s[22..], (short)1);
        BitConverter.TryWriteBytes(s[24..], Dictation.SampleRate);
        BitConverter.TryWriteBytes(s[28..], Dictation.SampleRate * 2);
        BitConverter.TryWriteBytes(s[32..], (short)2);
        BitConverter.TryWriteBytes(s[34..], (short)16);
        "data"u8.CopyTo(s[36..]);
        BitConverter.TryWriteBytes(s[40..], data);
        return bytes;
    }
}
