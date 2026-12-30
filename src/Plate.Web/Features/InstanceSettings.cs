using Plate.Core.Domain;

namespace Plate.Web.Features;

/// <summary>The public origin of a self-hosted instance, including any nonstandard port.</summary>
public sealed record InstanceSettings(Uri? PublicUrl, string TimeZone)
{
    public string Origin => PublicUrl?.GetLeftPart(UriPartial.Authority) ?? "https://plate.peychev.uk";

    public static InstanceSettings Read(IConfiguration config)
    {
        Uri? url = null;
        if (config["Plate:PublicUrl"] is { } address &&
            (!Uri.TryCreate(address, UriKind.Absolute, out url) || url.HostNameType != UriHostNameType.Dns
             || !(url.Scheme == "https" || (url.Scheme == "http" && url.Host == "localhost"))
             || url.UserInfo.Length != 0 || url.PathAndQuery != "/" || url.Fragment.Length != 0))
        {
            throw new InvalidOperationException("Plate:PublicUrl must be an HTTPS origin or http://localhost with an optional port.");
        }

        var zone = config["Plate:TimeZone"] ?? UserProfile.DefaultTimeZoneId;
        if (zone.Length > 64 || !ProfileRules.IsValidTimeZone(zone))
        {
            throw new InvalidOperationException("Plate:TimeZone must be a valid time zone ID.");
        }

        return new(url, zone);
    }
}
