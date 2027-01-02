using FluentAssertions;
using Plate.Web.Features;

namespace Plate.Web.Tests;

public class ImageMetadataTests
{
    [Theory]
    [InlineData("jpg")]
    [InlineData("png")]
    [InlineData("webp")]
    public void Removes_gps_without_changing_the_image_and_rejects_truncation(string extension)
    {
        var original = UploadFixtures.Read($"gps.{extension}");
        var clean = UploadFixtures.Read($"clean.{extension}");
        var type = ImageSniffer.ContentType(original)!;
        ImageMetadata.Strip(original, type).Should().Equal(clean);
        ImageMetadata.Strip(clean, type).Should().Equal(clean);
        for (int i = 0; i < original.Length; i++)
            ImageMetadata.Strip(original[..i], type).Should().BeNull();
    }

    [Fact]
    public void Jpeg_preserves_restart_fill_bytes_and_drops_private_segments_and_appended_images()
    {
        var clean = UploadFixtures.Read("clean.jpg");
        byte[] withRestart = [.. clean[..^2], 0xff, 0xff, 0xd0, 0x11, 0xff, 0xd9];
        ImageMetadata.Strip(withRestart, "image/jpeg").Should().Equal(withRestart);
        byte[] combined = [.. clean[..2], 0xff, 0xec, 0, 4, 1, 2, .. clean[2..], .. UploadFixtures.Read("gps.jpg")];
        ImageMetadata.Strip(combined, "image/jpeg").Should().Equal(clean);
    }
}
