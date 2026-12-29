namespace Plate.Core.Domain;

/// <summary>A browser that shows the app's notifications (SPEC 4). Its endpoint is a secret address at the push service.</summary>
public class PushSubscription
{
    public const int MaxEndpointLength = 1000;

    /// <summary>Phones and computers one account can have; the oldest makes room for a new one.</summary>
    public const int MaxPerUser = 10;

    public int Id { get; set; }
    public string UserId { get; set; } = "";
    public string Endpoint { get; set; } = "";

    /// <summary>The browser's public key and secret, base64url, with which only that browser can read a message (RFC 8291).</summary>
    public string P256dh { get; set; } = "";
    public string Auth { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}
