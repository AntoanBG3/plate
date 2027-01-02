namespace Plate.Web.Tests;

public static class UploadFixtures
{
    // 2 × 2 blue pixels, with and without synthetic GPS coordinates (1 N, 2 E).
    public static byte[] Read(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,
        "..", "..", "..", "..", "Fixtures", "uploads", name));
}
