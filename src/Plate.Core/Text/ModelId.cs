namespace Plate.Core.Text;

public static class ModelId
{
    /// <summary>
    /// "some/model" for "some/model-20260917": OpenRouter's lists give the first, and some of its answers name the version that ran.
    /// </summary>
    public static string WithoutDate(string id) =>
        id.Length > 9 && id[^9] == '-' && id[^8..].All(char.IsAsciiDigit) ? id[..^9] : id;
}
