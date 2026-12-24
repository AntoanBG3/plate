namespace Plate.Core.Domain;

/// <summary>The photo of an exercise, in its own table so that lists of exercises never load it (SPEC 14.12).</summary>
public class ExercisePhoto
{
    /// <summary>The app shrinks a photo before it is sent; the whole form has to fit in a request of 1 MB.</summary>
    public const int MaxBytes = 900 * 1024;

    public int ExerciseId { get; set; }
    public Exercise Exercise { get; set; } = null!;
    public string ContentType { get; set; } = "";
    public byte[] Bytes { get; set; } = [];

    /// <summary>Goes in the photo's address, so that a replaced photo isn't shown from the browser's cache.</summary>
    public DateTimeOffset UpdatedAt { get; set; }
}
