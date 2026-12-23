namespace Plate.Core.Domain;

/// <summary>
/// A single-use link to reset a non-Dev account's password (SPEC 9 and 12). Not user-owned: only the developer makes
/// and revokes reset links, and only the token's SHA-256 hash is stored, so a link can be shown once and never again.
/// </summary>
public class PasswordReset
{
    public int Id { get; set; }
    public byte[] TokenHash { get; set; } = [];
    public string UserId { get; set; } = "";

    /// <summary>The account that made it in the admin area; null when made outside a web request.</summary>
    public string? CreatedByUserId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? UsedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

/// <summary>What happened to a reset link; only an open one can be used.</summary>
public enum PasswordResetStatus
{
    Open,
    Used,
    Revoked,
    Expired,
}

/// <summary>How long a reset link lasts, its status and its token (SPEC 9).</summary>
public static class PasswordResetRules
{
    public const int ExpiryHours = 24;

    /// <summary>Used, then revoked, then expired: what happened to it matters more than the clock.</summary>
    public static PasswordResetStatus Status(PasswordReset reset, DateTimeOffset now) =>
        reset.UsedAt is not null ? PasswordResetStatus.Used
        : reset.RevokedAt is not null ? PasswordResetStatus.Revoked
        // The same test as the redemption's SQL condition, ExpiresAt > now.
        : reset.ExpiresAt <= now ? PasswordResetStatus.Expired
        : PasswordResetStatus.Open;

    /// <summary><see cref="Status"/> is Open, as a query the database can run.</summary>
    public static IQueryable<PasswordReset> WhereOpen(this IQueryable<PasswordReset> resets, DateTimeOffset now) =>
        resets.Where(r => r.UsedAt == null && r.RevokedAt == null && r.ExpiresAt > now);

    /// <summary>A new link token (32 random bytes, base64url) and its SHA-256 hash.</summary>
    public static (string Token, byte[] Hash) NewToken() => InviteRules.NewToken();

    /// <summary>SHA-256 of the token as typed. Anything hashes; a malformed token simply matches no reset.</summary>
    public static byte[] Hash(string token) => InviteRules.Hash(token);
}
