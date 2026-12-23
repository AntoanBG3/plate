namespace Plate.Core.Domain;

/// <summary>What was measured on one day: the weight and, when the person took it, the waist (SPEC 4 and 14.2).</summary>
public class BodyweightEntry
{
    public int Id { get; set; }
    public string UserId { get; set; } = "";

    /// <summary>The day in the user's time zone. One entry per user and day.</summary>
    public DateOnly Date { get; set; }

    public decimal WeightKg { get; set; }

    /// <summary>Null when only the weight was measured.</summary>
    public decimal? WaistCm { get; set; }
}
