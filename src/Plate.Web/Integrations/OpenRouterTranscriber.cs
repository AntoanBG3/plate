using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Plate.Core.Speech;
using Plate.Core.Text;

namespace Plate.Web.Integrations;

/// <summary>
/// Turns a dictated recording into text with an OpenRouter speech-to-text model (SPEC 6.7). The WAV goes base64 in a
/// JSON body to audio/transcriptions. No language is sent: the model detects it, so Bulgarian with English food names
/// in it comes back as spoken. The audio is never stored or logged.
/// </summary>
public class OpenRouterTranscriber(HttpClient http, ILogger<OpenRouterTranscriber> log)
{
    /// <summary>Per attempt; settable so tests don't wait. A minute of audio takes a second or two.</summary>
    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(25);

    /// <summary>A word the bundled sample says ("Two hundred grams of chicken breast and one banana.").</summary>
    public const string SampleWord = "banana";

    /// <summary>Transcribes the bundled sample recording: null when the model hears it, otherwise what went wrong.</summary>
    public async Task<LocalText?> TestAsync(string apiKey, string model, CancellationToken ct)
    {
        var result = await TranscribeAsync(await SampleAsync(ct), apiKey, model, ct);
        return result.Text is not { } text ? result.Error
            : text.Contains(SampleWord, StringComparison.OrdinalIgnoreCase) ? null
            : new LocalText("The model misheard the sample recording (heard \"{0}\").", text);
    }

    /// <summary>A 16 kHz mono recording of an English food description, embedded in the app.</summary>
    public static async Task<byte[]> SampleAsync(CancellationToken ct)
    {
        await using var stream = typeof(OpenRouterTranscriber).Assembly.GetManifestResourceStream("Plate.Web.Integrations.Assets.sample-speech.wav")
            ?? throw new InvalidOperationException("The sample recording isn't embedded.");
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, ct);
        return buffer.ToArray();
    }

    /// <summary>One retry on a server error or a dropped connection; a timeout isn't retried, as the user is waiting.</summary>
    public async Task<TranscriptionResult> TranscribeAsync(byte[] wav, string apiKey, string model, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["model"] = model,
            ["input_audio"] = new JsonObject { ["data"] = Convert.ToBase64String(wav), ["format"] = "wav" },
        };
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(AttemptTimeout);
            var call = new AiAttempt(log, "transcriber", model, attempt);
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "audio/transcriptions") { Content = JsonContent.Create(body) };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                request.Options.Set(AiUsageRecorder.ModelOption, model);
                using var response = await http.SendAsync(request, timeout.Token);
                call.Answered(response.StatusCode);
                if ((int)response.StatusCode >= 500 && attempt == 1)
                {
                    call.Retrying(AiAttempt.ErrorStatus);
                    continue;
                }

                if (!response.IsSuccessStatusCode)
                {
                    call.Failed(AiAttempt.ErrorStatus);
                    var error = await response.Content.ReadAsStringAsync(timeout.Token);
                    log.LogWarning("OpenRouter returned {Status} for {Model} transcribing: {Body}", (int)response.StatusCode, model, error.Length > 500 ? error[..500] : error);
                    return TranscriptionResult.Failed(Dictation.Unavailable, model);
                }

                var result = Read(await response.Content.ReadAsStringAsync(timeout.Token), model);
                if (result.Error == Dictation.Unavailable)
                {
                    call.Failed(AiAttempt.Unreadable);
                }

                return result;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                log.LogWarning("{Model} took longer than {Seconds} s to transcribe", model, AttemptTimeout.TotalSeconds);
                call.Failed(AiAttempt.TimedOut);
                return TranscriptionResult.Failed(Dictation.Unavailable, model);
            }
            catch (HttpRequestException ex)
            {
                log.LogWarning(ex, "OpenRouter request failed transcribing (attempt {Attempt})", attempt);
                if (attempt == 1)
                {
                    call.Retrying(AiAttempt.Reason(ex));
                }
                else
                {
                    call.Failed(AiAttempt.Reason(ex));
                }
            }
            catch (Exception ex) when (call.Unhandled(ex, ct))
            {
                throw;
            }
        }

        return TranscriptionResult.Failed(Dictation.Unavailable, model);
    }

    /// <summary>
    /// The answer's text, tidied for the text box: silence or sound tags alone mean nothing was heard. An answer with
    /// no text at all (an error object, a page from a proxy) is a failure, not silence.
    /// </summary>
    internal TranscriptionResult Read(string answer, string model)
    {
        try
        {
            if (JsonNode.Parse(answer) is JsonObject o && o["text"] is JsonValue v && v.TryGetValue<string>(out var text))
            {
                return Dictation.Clean(text) is { } clean
                    ? new TranscriptionResult(clean, null, model)
                    : TranscriptionResult.Failed(Dictation.TooShort, model);
            }
        }
        catch (System.Text.Json.JsonException)
        {
            // Not JSON: logged below like any other answer without text.
        }

        log.LogWarning("{Model} answered without a transcript: {Body}", model, answer.Length > 500 ? answer[..500] : answer);
        return TranscriptionResult.Failed(Dictation.Unavailable, model);
    }
}

/// <summary>The voice input model when a key is set and it isn't off; otherwise the microphone is hidden (SPEC 6.7).</summary>
public class SwitchingTranscriber(OpenRouterSettings settings, IServiceProvider services) : ISpeechTranscriber
{
    public async Task<bool> IsAvailableAsync(CancellationToken ct) =>
        await settings.GetModelAsync(AiTask.Transcriber, ct) != AiTasks.Off && await settings.GetKeyAsync(ct) is not null;

    public async Task<TranscriptionResult> TranscribeAsync(SpeechClip clip, CancellationToken ct)
    {
        var model = await settings.GetModelAsync(AiTask.Transcriber, ct);
        return model == AiTasks.Off || await settings.GetKeyAsync(ct) is not { } key
            ? TranscriptionResult.Failed(Dictation.Unavailable, null)
            : await services.GetRequiredService<OpenRouterTranscriber>().TranscribeAsync(clip.Wav, key, model, ct);
    }
}
