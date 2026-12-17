using System.Buffers.Binary;
using FluentAssertions;
using Plate.Core.Speech;

namespace Plate.Core.Tests;

public class DictationTests
{
    /// <summary>A WAV file as the browser encodes it, with the given header fields and an optional chunk before fmt.</summary>
    internal static byte[] Wav(double seconds, int rate = Dictation.SampleRate, int channels = 1, int bits = 16, int format = 1, byte[]? extraChunk = null)
    {
        var data = (int)(seconds * rate) * channels * (bits / 8);
        var extra = extraChunk ?? [];
        var bytes = new byte[44 + extra.Length + data];
        var s = bytes.AsSpan();
        "RIFF"u8.CopyTo(s);
        BinaryPrimitives.WriteInt32LittleEndian(s[4..], bytes.Length - 8);
        "WAVE"u8.CopyTo(s[8..]);
        extra.CopyTo(s[12..]);
        var at = 12 + extra.Length;
        "fmt "u8.CopyTo(s[at..]);
        BinaryPrimitives.WriteInt32LittleEndian(s[(at + 4)..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(s[(at + 8)..], (short)format);
        BinaryPrimitives.WriteInt16LittleEndian(s[(at + 10)..], (short)channels);
        BinaryPrimitives.WriteInt32LittleEndian(s[(at + 12)..], rate);
        BinaryPrimitives.WriteInt32LittleEndian(s[(at + 16)..], rate * channels * bits / 8);
        BinaryPrimitives.WriteInt16LittleEndian(s[(at + 20)..], (short)(channels * bits / 8));
        BinaryPrimitives.WriteInt16LittleEndian(s[(at + 22)..], (short)bits);
        "data"u8.CopyTo(s[(at + 24)..]);
        BinaryPrimitives.WriteInt32LittleEndian(s[(at + 28)..], data);
        return bytes;
    }

    [Fact]
    public void A_browser_recording_is_accepted_with_its_length()
    {
        var check = Dictation.Check(Wav(4.25));

        check.Error.Should().BeNull();
        check.Clip!.Duration.Should().Be(TimeSpan.FromSeconds(4.25));
    }

    [Fact]
    public void Chunks_before_the_format_are_skipped()
    {
        // A LIST chunk with an odd length is padded to an even one.
        byte[] list = [.. "LIST"u8, 3, 0, 0, 0, (byte)'a', (byte)'b', (byte)'c', 0];

        Dictation.Check(Wav(1, extraChunk: list)).Clip.Should().NotBeNull();
    }

    [Theory]
    [InlineData(44_100, 1, 16, 1)]
    [InlineData(16_000, 2, 16, 1)]
    [InlineData(16_000, 1, 8, 1)]
    [InlineData(16_000, 1, 32, 3)]
    public void Only_16_bit_mono_pcm_at_16_khz_is_accepted(int rate, int channels, int bits, int format) =>
        Dictation.Check(Wav(1, rate, channels, bits, format)).Error.Should().Be(Dictation.Unreadable);

    [Fact]
    public void Anything_that_is_not_a_wave_file_is_unreadable()
    {
        Dictation.Check([]).Error.Should().Be(Dictation.Unreadable);
        Dictation.Check("OggS not a wave file"u8.ToArray()).Error.Should().Be(Dictation.Unreadable);
    }

    [Fact]
    public void A_data_chunk_longer_than_the_file_is_unreadable()
    {
        var wav = Wav(1);
        Array.Resize(ref wav, wav.Length - 100);

        Dictation.Check(wav).Error.Should().Be(Dictation.Unreadable);
    }

    [Fact]
    public void Half_a_sample_or_a_header_that_disagrees_with_itself_is_unreadable()
    {
        var odd = Wav(1);
        BinaryPrimitives.WriteInt32LittleEndian(odd.AsSpan(40), 31_999);
        var wrongByteRate = Wav(1);
        BinaryPrimitives.WriteInt32LittleEndian(wrongByteRate.AsSpan(28), 16_000);
        var wrongBlockAlign = Wav(1);
        BinaryPrimitives.WriteInt16LittleEndian(wrongBlockAlign.AsSpan(32), 4);

        Dictation.Check(odd).Error.Should().Be(Dictation.Unreadable);
        Dictation.Check(wrongByteRate).Error.Should().Be(Dictation.Unreadable);
        Dictation.Check(wrongBlockAlign).Error.Should().Be(Dictation.Unreadable);
    }

    [Fact]
    public void Data_before_the_format_is_unreadable()
    {
        byte[] data = [.. "data"u8, 2, 0, 0, 0, 0, 0];

        Dictation.Check(Wav(1, extraChunk: data)).Error.Should().Be(Dictation.Unreadable);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0.49)]
    public void A_tap_is_too_short(double seconds) =>
        Dictation.Check(Wav(seconds)).Error.Should().Be(Dictation.TooShort);

    [Fact]
    public void Half_a_second_and_the_minute_with_its_slack_are_accepted()
    {
        Dictation.Check(Wav(0.5)).Clip.Should().NotBeNull();
        Dictation.Check(Wav(61)).Clip.Should().NotBeNull();
        Wav(Dictation.MaxDuration.TotalSeconds).Length.Should().Be(Dictation.MaxBytes);
    }

    [Fact]
    public void Past_the_minute_is_too_long()
    {
        // Past the byte limit the file isn't even read, so a long recording can't reach the model.
        Dictation.Check(new byte[Dictation.MaxBytes + 1]).Error.Should().Be(Dictation.TooLong);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("   ", null)]
    [InlineData("[BLANK_AUDIO]", null)]
    [InlineData("  ...  ", null)]
    [InlineData("200 g chicken breast", "200 g chicken breast")]
    [InlineData("  две яйца\nи   филия хляб ", "две яйца и филия хляб")]
    [InlineData("[music] 150 g rice [Music]", "150 g rice")]
    [InlineData("кафе (с мляко)", "кафе (с мляко)")]
    public void A_transcript_is_tidied_for_the_text_box(string? transcript, string? expected) =>
        Dictation.Clean(transcript).Should().Be(expected);

    [Fact]
    public void A_transcript_is_cut_to_the_text_box_length()
    {
        var text = Dictation.Clean(string.Join(' ', Enumerable.Repeat("banana", 300)))!;

        text.Length.Should().BeLessThanOrEqualTo(Dictation.MaxTextLength);
        text.Should().NotEndWith(" ");
    }
}
