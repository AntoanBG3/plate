using System.Buffers.Binary;
using System.Text.RegularExpressions;
using Plate.Core.Text;

namespace Plate.Core.Speech;

/// <summary>A dictated recording as the browser sends it: 16-bit PCM WAV, mono, 16 kHz (SPEC 6.7).</summary>
public sealed record SpeechClip(byte[] Wav, TimeSpan Duration);

/// <summary>What the transcription model heard: the text, or why there is none. The model is null when none was asked.</summary>
public sealed record TranscriptionResult(string? Text, LocalText? Error, string? Model)
{
    /// <summary>No text, and why.</summary>
    public static TranscriptionResult Failed(LocalText error, string? model) => new(null, error, model);
}

/// <summary>Turns a dictated recording into text (SPEC 6.7).</summary>
public interface ISpeechTranscriber
{
    /// <summary>A key is set and the transcription model isn't off, so the microphone is shown.</summary>
    Task<bool> IsAvailableAsync(CancellationToken ct);

    Task<TranscriptionResult> TranscribeAsync(SpeechClip clip, CancellationToken ct);
}

/// <summary>The outcome of checking an uploaded recording: the clip, or the message to show.</summary>
public sealed record ClipCheck(SpeechClip? Clip, LocalText? Error);

/// <summary>
/// The rules for a dictated recording (SPEC 6.7): what the server accepts and how a transcript is tidied before it is
/// put in the text box. Pure, so the limits are tested without a browser or a model.
/// </summary>
public static partial class Dictation
{
    public const int SampleRate = 16_000;
    public const int MaxSeconds = 60;

    /// <summary>The browser stops at <see cref="MaxSeconds"/>; a second more covers the stop arriving late.</summary>
    public static readonly TimeSpan MaxDuration = TimeSpan.FromSeconds(MaxSeconds + 1);

    /// <summary>Shorter than this is a tap, not speech.</summary>
    public static readonly TimeSpan MinDuration = TimeSpan.FromMilliseconds(500);

    /// <summary>The longest clip the browser makes: a 44-byte header and 16-bit samples.</summary>
    public static readonly int MaxBytes = 44 + (int)(MaxDuration.TotalSeconds * SampleRate * 2);

    /// <summary>The longest transcript kept, the same as the text box (SPEC 7 Food).</summary>
    public const int MaxTextLength = 1000;

    public static readonly LocalText Unreadable = new LocalText("That recording can't be read. Try again.");
    public static readonly LocalText TooShort = new LocalText("Didn't catch that. Try again.");
    public static readonly LocalText TooLong = new LocalText("Record up to a minute at a time.");
    public static readonly LocalText Unavailable = new LocalText("Couldn't turn that into text. Try again or type it.");

    /// <summary>
    /// Accepts a RIFF WAVE file with 16-bit PCM, one channel at 16 kHz, between half a second and a minute long.
    /// Chunks other than fmt and data are skipped; a data chunk longer than the file, or holding half a sample, is
    /// refused. The byte limit alone keeps the data within <see cref="MaxDuration"/>.
    /// </summary>
    public static ClipCheck Check(byte[] bytes)
    {
        if (bytes.Length > MaxBytes)
        {
            return new ClipCheck(null, TooLong);
        }

        var span = bytes.AsSpan();
        if (span.Length < 12 || !Tag(span, 0, "RIFF"u8) || !Tag(span, 8, "WAVE"u8))
        {
            return new ClipCheck(null, Unreadable);
        }

        var formatOk = false;
        for (var at = 12; at + 8 <= span.Length;)
        {
            var size = BinaryPrimitives.ReadUInt32LittleEndian(span[(at + 4)..]);
            var body = at + 8;
            if (size > (uint)(span.Length - body))
            {
                return new ClipCheck(null, Unreadable);
            }

            if (Tag(span, at, "fmt "u8))
            {
                // PCM, mono, 16 kHz, 32,000 bytes a second, 2 bytes a frame, 16 bits.
                formatOk = size >= 16
                    && BinaryPrimitives.ReadUInt16LittleEndian(span[body..]) == 1
                    && BinaryPrimitives.ReadUInt16LittleEndian(span[(body + 2)..]) == 1
                    && BinaryPrimitives.ReadUInt32LittleEndian(span[(body + 4)..]) == SampleRate
                    && BinaryPrimitives.ReadUInt32LittleEndian(span[(body + 8)..]) == SampleRate * 2
                    && BinaryPrimitives.ReadUInt16LittleEndian(span[(body + 12)..]) == 2
                    && BinaryPrimitives.ReadUInt16LittleEndian(span[(body + 14)..]) == 16;
            }
            else if (Tag(span, at, "data"u8))
            {
                if (!formatOk || size % 2 == 1)
                {
                    return new ClipCheck(null, Unreadable);
                }

                var duration = TimeSpan.FromSeconds(size / 2 / (double)SampleRate);
                return duration < MinDuration ? new ClipCheck(null, TooShort) : new ClipCheck(new SpeechClip(bytes, duration), null);
            }

            // Chunks are padded to an even length.
            at = body + (int)size + (int)(size & 1);
        }

        return new ClipCheck(null, Unreadable);
    }

    /// <summary>
    /// The transcript as it goes in the text box: sound tags such as "[music]" or "[BLANK_AUDIO]" removed, whitespace
    /// collapsed to single spaces, at most <see cref="MaxTextLength"/> characters. Null when no word is left.
    /// </summary>
    public static string? Clean(string? transcript)
    {
        if (string.IsNullOrWhiteSpace(transcript))
        {
            return null;
        }

        var text = Spaces().Replace(SoundTags().Replace(transcript, " "), " ").Trim();
        if (!text.Any(char.IsLetterOrDigit))
        {
            return null;
        }

        return text.Length <= MaxTextLength ? text : text[..MaxTextLength].TrimEnd();
    }

    private static bool Tag(ReadOnlySpan<byte> span, int at, ReadOnlySpan<byte> tag) =>
        span.Length >= at + 4 && span.Slice(at, 4).SequenceEqual(tag);

    [GeneratedRegex(@"\[[^\]]*\]")]
    private static partial Regex SoundTags();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
