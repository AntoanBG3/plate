using Plate.Core.Domain;
using Plate.Web.Data;
using Plate.Web.Features.Admin;
using Plate.Web.Features.Feedback;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Features.Users;

/// <summary>
/// Redeeming a single-use password reset link on the reset page (SPEC 9 and 12).
/// The developer makes them with <see cref="Admin.PasswordResetAdmin"/>.
/// </summary>
public class PasswordResetService(
    AppDbContext db,
    UserManager<AppUser> users,
    AdminAuditLog audit,
    IFeedbackNotifier notifier,
    TimeProvider time)
{
    public async Task<OpenPasswordReset?> FindOpenAsync(string token, CancellationToken ct)
    {
        var hash = PasswordResetRules.Hash(token);
        var userId = await db.PasswordResets.AsNoTracking().WhereOpen(time.GetUtcNow())
            .Where(r => r.TokenHash == hash)
            .Select(r => r.UserId)
            .SingleOrDefaultAsync(ct);
        if (userId is null)
        {
            return null;
        }

        var user = await users.FindByIdAsync(userId);
        if (user is null || await users.IsInRoleAsync(user, AdminPolicy.Role))
        {
            return null;
        }

        return new OpenPasswordReset(user.Email ?? "");
    }

    /// <summary>
    /// Marks the reset link used, sets the new password, clears any lockout and rotates the security stamp in one
    /// transaction. Under concurrent submissions the second update waits on the first one's row lock and matches
    /// nothing. If the password is rejected (e.g. too short), the transaction rolls back and the link stays open.
    /// </summary>
    public async Task<PasswordResetRedemption> RedeemAsync(string token, string newPassword, CancellationToken ct)
    {
        var hash = PasswordResetRules.Hash(token);
        var now = time.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var claimed = await db.PasswordResets.WhereOpen(now).Where(r => r.TokenHash == hash)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.UsedAt, now), ct);
        if (claimed == 0)
        {
            return PasswordResetRedemption.Invalid;
        }

        var reset = await db.PasswordResets.SingleAsync(r => r.TokenHash == hash, ct);
        var user = await users.FindByIdAsync(reset.UserId);
        if (user is null || await users.IsInRoleAsync(user, AdminPolicy.Role))
        {
            await transaction.RollbackAsync(ct);
            return PasswordResetRedemption.Invalid;
        }

        var result = await users.ResetPasswordAsync(user, await users.GeneratePasswordResetTokenAsync(user), newPassword);
        if (!result.Succeeded)
        {
            await transaction.RollbackAsync(ct);
            var errors = result.Errors.Select(Message).Distinct().ToList();
            return new PasswordResetRedemption(PasswordResetRedemptionStatus.Failed, null, user.Email, errors);
        }

        await users.SetLockoutEndDateAsync(user, null);
        await users.ResetAccessFailedCountAsync(user);
        await transaction.CommitAsync(ct);

        await audit.WriteAsync(AuditActions.PasswordResetLinkUse, user.Email, reset.Id.ToString(), ct);
        notifier.EnqueueText($"{Brand.Name}: {user.Email} reset their password with a reset link.");
        return new PasswordResetRedemption(PasswordResetRedemptionStatus.Redeemed, user, user.Email, []);
    }

    private static string Message(IdentityError error) => error.Code switch
    {
        "PasswordTooShort" => "The password needs at least 12 characters.",
        _ => error.Description,
    };
}

public sealed record OpenPasswordReset(string Email);

public enum PasswordResetRedemptionStatus
{
    Redeemed,

    /// <summary>The token is unknown, used, revoked or expired. The page says the same for all four.</summary>
    Invalid,

    /// <summary>The password was rejected (too short); the link stays open.</summary>
    Failed,
}

public sealed record PasswordResetRedemption(
    PasswordResetRedemptionStatus Status,
    AppUser? User,
    string? Email,
    IReadOnlyList<string> Errors)
{
    public static readonly PasswordResetRedemption Invalid = new(PasswordResetRedemptionStatus.Invalid, null, null, []);
}
