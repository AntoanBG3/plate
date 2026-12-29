using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using Plate.Core.Domain;
using Plate.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Features.Push;

/// <summary>One notification, as <c>sw.js</c> reads it.</summary>
/// <param name="Url">The page a tap opens.</param>
/// <param name="Tag">A new notification replaces the one with the same tag.</param>
public record PushNotification(
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("body")] string Body,
    [property: JsonPropertyName("url")] string Url,
    [property: JsonPropertyName("tag")] string Tag);

public enum PushResult
{
    Sent,

    /// <summary>The browser no longer takes messages; its subscription has been deleted.</summary>
    Gone,

    /// <summary>The push service didn't answer or refused.</summary>
    Failed,
}

/// <summary>Sends notifications to browsers through their makers' push services (SPEC 6.9).</summary>
public class PushSender(AppDbContext db, PushKeys keys, IHttpClientFactory http, TimeProvider time, ILogger<PushSender> log)
{
    public const string HttpClientName = "push";

    /// <summary>Whom a push service can write to about this server.</summary>
    private const string Subject = "https://plate.peychev.uk";

    /// <summary>
    /// The push services of Chrome, Firefox, Safari and Edge. The browser supplies the address the server then calls, so
    /// anything else is refused: it could point into the server's own network.
    /// </summary>
    public static bool IsPushService(string endpoint) =>
        endpoint.Length <= PushSubscription.MaxEndpointLength
        && Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
        && uri is { Scheme: "https", IsDefaultPort: true, UserInfo: "" }
        && (uri.IdnHost is "fcm.googleapis.com" or "updates.push.services.mozilla.com"
            || uri.IdnHost.EndsWith(".push.apple.com", StringComparison.Ordinal)
            || uri.IdnHost.EndsWith(".notify.windows.com", StringComparison.Ordinal));

    /// <param name="keep">How long the push service holds it for a phone it can't reach.</param>
    public async Task<PushResult> SendAsync(PushSubscription to, PushNotification notification, TimeSpan keep, CancellationToken ct)
    {
        var endpoint = new Uri(to.Endpoint);
        using var key = await keys.GetAsync(ct);
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new ByteArrayContent(WebPushMessage.Encrypt(JsonSerializer.SerializeToUtf8Bytes(notification), to.P256dh, to.Auth)),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        request.Content.Headers.ContentEncoding.Add("aes128gcm");
        request.Headers.TryAddWithoutValidation("Authorization", WebPushMessage.Authorization(endpoint, key, Subject, time.GetUtcNow()));
        request.Headers.Add("TTL", ((int)keep.TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture));
        request.Headers.Add("Urgency", "high");

        try
        {
            using var client = http.CreateClient(HttpClientName);
            using var response = await client.SendAsync(request, ct);
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            {
                await db.PushSubscriptions.IgnoreQueryFilters().Where(s => s.Id == to.Id).ExecuteDeleteAsync(ct);
                return PushResult.Gone;
            }

            if (response.IsSuccessStatusCode)
            {
                return PushResult.Sent;
            }

            // The path is the browser's secret address, so only the service's name is logged.
            log.LogWarning("Push service {Host} answered {Status}.", endpoint.Host, (int)response.StatusCode);
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            log.LogWarning("Push service {Host} didn't answer: {Error}.", endpoint.Host, ex.GetType().Name);
        }

        return PushResult.Failed;
    }
}
