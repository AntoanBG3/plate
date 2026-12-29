using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Plate.Web.Data;

namespace Plate.Web.Features.Admin;

/// <summary>
/// The passkey unlock for the admin area (SPEC 12): a second cookie next to the sign-in cookie. It names the account and
/// its security stamp, so it stops working on log out everywhere or a password change, and it lasts 12 hours from the
/// last admin request and 7 days from the last passkey at most. What could do harm (<see cref="AdminPolicy.Confirmed"/>)
/// needs a passkey used within the last 10 minutes besides; using one again replaces the cookie. Locking also writes
/// down when, so that a cookie from before it is refused on any device: a request already under way at the lock can
/// answer after it with a renewed cookie.
/// </summary>
public static class AdminUnlock
{
    public const string Scheme = "GymAdmin";
    public static readonly TimeSpan Idle = TimeSpan.FromHours(12);
    public static readonly TimeSpan Max = TimeSpan.FromDays(7);
    public static readonly TimeSpan Confirmed = TimeSpan.FromMinutes(10);

    // The cookie is written again at most this often. The default, after half its time, would end an unlock used once
    // more in its sixth hour 12 hours after the first request instead of the last.
    private static readonly TimeSpan RenewAfter = TimeSpan.FromMinutes(10);
    private const string StampClaim = "stamp";
    private const string UnlockedAtClaim = "unlocked_at";
    private const string LockedAtToken = "locked_at";

    public static void Configure(CookieAuthenticationOptions o, bool hostCookies)
    {
        o.Cookie.Name = hostCookies ? "__Host-gym.admin" : "gym.admin";
        o.Cookie.Path = "/";
        o.Cookie.HttpOnly = true;
        // Lax like the sign-in cookie, so coming back from Cloudflare Access's login keeps the unlock. Every admin
        // write is a POST with an anti-forgery token.
        o.Cookie.SameSite = SameSiteMode.Lax;
        o.Cookie.SecurePolicy = hostCookies ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
        o.ExpireTimeSpan = Idle;
        o.SlidingExpiration = true;
        o.Events.OnCheckSlidingExpiration = c =>
        {
            c.ShouldRenew = c.ElapsedTime >= RenewAfter;
            return Task.CompletedTask;
        };
    }

    public static Task SignInAsync(HttpContext http, string userId, string? stamp, DateTimeOffset now)
    {
        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, userId),
            new Claim(StampClaim, stamp ?? ""),
            new Claim(UnlockedAtClaim, now.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)),
        ], Scheme);
        // Persistent: iOS ends an installed app's session cookies each time it closes the app.
        return http.SignInAsync(Scheme, new ClaimsPrincipal(identity), new AuthenticationProperties { IsPersistent = true });
    }

    /// <summary>The unlock that let this request in, set by <see cref="AdminHandler"/>; null outside the admin area.</summary>
    public static AdminUnlockState? Current(HttpContext http) => http.Items[typeof(AdminUnlockState)] as AdminUnlockState;

    internal static void SetCurrent(HttpContext http, AdminUnlockState state) => http.Items[typeof(AdminUnlockState)] = state;

    /// <summary>Ends every unlock of this account, on every device.</summary>
    public static async Task LockAsync(HttpContext http, UserManager<AppUser> users, AppUser user, DateTimeOffset now)
    {
        await users.SetAuthenticationTokenAsync(user, Scheme, LockedAtToken, now.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
        await ForgetAsync(http);
    }

    /// <summary>Removes the cookie, where something else has already ended the unlock.</summary>
    public static Task ForgetAsync(HttpContext http) => http.SignOutAsync(Scheme);

    /// <summary>Whether an address is a page of the admin area to go on to after the unlock, which its own page isn't.</summary>
    public static bool IsPage(string? url)
    {
        var path = (url ?? "").Split('?', '#')[0];
        return path == "/admin"
            || (path.StartsWith("/admin/", StringComparison.Ordinal) && !path.TrimEnd('/').Equals("/admin/unlock", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The unlock in force, or null when there is no valid one for this account.</summary>
    public static async Task<AdminUnlockState?> ReadAsync(HttpContext http, UserManager<AppUser> users, AppUser user, DateTimeOffset now)
    {
        var result = await http.AuthenticateAsync(Scheme);
        if (!result.Succeeded || Read(result.Principal, result.Properties.ExpiresUtc, user.Id, await users.GetSecurityStampAsync(user), now) is not { } state)
        {
            return null;
        }

        var lockedAt = await users.GetAuthenticationTokenAsync(user, Scheme, LockedAtToken);
        return lockedAt is not null && state.ConfirmedAt <= FromMilliseconds(lockedAt) ? null : state;
    }

    private static DateTimeOffset FromMilliseconds(string value) => DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(value, CultureInfo.InvariantCulture));

    /// <summary>The checks on an authenticated unlock cookie, apart from its idle expiry, which the cookie handler enforces.</summary>
    internal static AdminUnlockState? Read(ClaimsPrincipal unlock, DateTimeOffset? idleExpiry, string userId, string? stamp, DateTimeOffset now)
    {
        if (unlock.FindFirstValue(ClaimTypes.NameIdentifier) != userId
            || unlock.FindFirstValue(StampClaim) != (stamp ?? "")
            || !long.TryParse(unlock.FindFirstValue(UnlockedAtClaim), NumberStyles.None, CultureInfo.InvariantCulture, out var milliseconds))
        {
            return null;
        }

        var confirmedAt = DateTimeOffset.FromUnixTimeMilliseconds(milliseconds);
        var hardLimit = confirmedAt + Max;
        if (now >= hardLimit)
        {
            return null;
        }

        return new AdminUnlockState(idleExpiry is { } idle && idle < hardLimit ? idle : hardLimit, confirmedAt);
    }
}

/// <summary>When the unlock ends, and when the passkey was last used for it.</summary>
public sealed record AdminUnlockState(DateTimeOffset Expires, DateTimeOffset ConfirmedAt)
{
    /// <summary>Whether the passkey was used within the last 10 minutes; <paramref name="spare"/> asks for some of them to be left.</summary>
    public bool IsConfirmed(DateTimeOffset now, TimeSpan spare = default) => now - ConfirmedAt < AdminUnlock.Confirmed - spare;
}
