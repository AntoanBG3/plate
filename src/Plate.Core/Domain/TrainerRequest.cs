namespace Plate.Core.Domain;

/// <summary>What the administrator answered to someone who asked to be a trainer.</summary>
public enum TrainerRequestStatus
{
    Pending,
    Approved,
    Declined,
}

/// <summary>An account's request for the trainer role (SPEC 14.13). One per account: asking again replaces the last one.</summary>
public class TrainerRequest
{
    public const int MaxMessageLength = 300;

    public string UserId { get; set; } = "";

    /// <summary>Why they want it, for the administrator; null when they wrote nothing.</summary>
    public string? Message { get; set; }

    public TrainerRequestStatus Status { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>When the administrator answered; null while it waits.</summary>
    public DateTimeOffset? DecidedAt { get; set; }
}
