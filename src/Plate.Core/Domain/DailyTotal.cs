namespace Plate.Core.Domain;

/// <summary>What a <see cref="DailyTotal"/> counts. Stored by name, so don't rename a value.</summary>
public enum TotalKind
{
    /// <summary>A way of logging food that was used: "food.text", "food.barcode".</summary>
    Feature,

    /// <summary>An unhandled error by where it happened and its type: "server.NpgsqlException", "client.TypeError".</summary>
    Error,

    /// <summary>A request to an outside service: "openrouter", "openfoodfacts".</summary>
    External,

    /// <summary>An OpenRouter call by task, with its cost: "parser", "label".</summary>
    Ai,
}

/// <summary>
/// How often something happened on one UTC day, over all accounts together (SPEC 11). It has no user, address, session or
/// time of day, and <see cref="Name"/> is always one of the app's own words, never something typed, scanned or logged.
/// </summary>
public class DailyTotal
{
    public const int MaxNameLength = 80;

    public DateOnly Day { get; set; }
    public TotalKind Kind { get; set; }
    public string Name { get; set; } = "";
    public long Count { get; set; }

    /// <summary>How many of them failed; only for <see cref="TotalKind.External"/> and <see cref="TotalKind.Ai"/>.</summary>
    public long Failures { get; set; }

    /// <summary>The time they took together; only for <see cref="TotalKind.External"/> and <see cref="TotalKind.Ai"/>.</summary>
    public long DurationMs { get; set; }

    /// <summary>US dollars, as OpenRouter reported them; only for <see cref="TotalKind.Ai"/>.</summary>
    public decimal Cost { get; set; }
}
