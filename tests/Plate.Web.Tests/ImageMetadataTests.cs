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
}
