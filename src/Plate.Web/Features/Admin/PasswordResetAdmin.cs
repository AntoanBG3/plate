using Plate.Core.Domain;
using Plate.Web.Data;
using Plate.Web.Features.Feedback;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Features.Admin;

/// <summary>
/// Making, listing and revoking one-time password reset links for non-Dev accounts (SPEC 9 and 12).
/// Redeeming one is <see cref="Users.PasswordResetService"/>. Every change is audited.
/// </summary>
public class PasswordResetAdmin(
    AppDbContext db,
    UserManager<AppUser> users,
    AdminAuditLog audit,
    FeedbackNotifier notifier,
    TimeProvider time)
{
    /// <summary>
    /// Makes a 24-hour reset link for a non-Dev account, revoking any open link that account already had.
    /// Returns the token once; only its SHA-256 hash is stored.
    /// </summary>
    public async Task<(PasswordReset Reset, string Token, AppUser Target)> CreateAsync(string? createdByUserId, string targetUserId, CancellationToken ct)
    {
        var target = await users.FindByIdAsync(targetUserId) ?? throw new NotFoundException();
        if (await users.IsInRoleAsync(target, AdminPolicy.Role))
        {
            throw new ValidationException($"{AdminPolicy.Role} accounts can only be reset over SSH.");
        }

        var now = time.GetUtcNow();
        var (token, hash) = PasswordResetRules.NewToken();
        var reset = new PasswordReset
        {
            TokenHash = hash,
            UserId = target.Id,
            CreatedByUserId = createdByUserId,
            CreatedAt = now,
            ExpiresAt = now.AddHours(PasswordResetRules.ExpiryHours),
        };

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.PasswordResets.WhereOpen(now).Where(r => r.UserId == target.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.RevokedAt, now), ct);
        db.PasswordResets.Add(reset);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        await audit.WriteAsync(AuditActions.PasswordResetLinkCreate, target.Email, reset.Id.ToString(), ct);
        notifier.EnqueueText($"{Brand.Name}: password reset link created for {target.Email} from {audit.Origin}.");
        return (reset, token, target);
    }

    /// <summary>Open reset links keyed by target user id (at most one per user).</summary>
    public async Task<Dictionary<string, OpenPasswordResetLink>> OpenByUserAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var rows = await db.PasswordResets.AsNoTracking().WhereOpen(now)
            .OrderByDescending(r => r.CreatedAt)
            .Select(r => new { r.UserId, r.Id, r.ExpiresAt })
            .ToListAsync(ct);
        var byUser = new Dictionary<string, OpenPasswordResetLink>();
        foreach (var row in rows)
        {
            byUser.TryAdd(row.UserId, new OpenPasswordResetLink(row.Id, row.ExpiresAt));
        }

        return byUser;
    }

    /// <summary>Ends an open link and returns the id of the account it was for.</summary>
    public async Task<string> RevokeAsync(int id, CancellationToken ct)
    {
        var reset = await db.PasswordResets.FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException();
        var now = time.GetUtcNow();
        if (PasswordResetRules.Status(reset, now) != PasswordResetStatus.Open)
        {
            throw new ValidationException("Only an open reset link can be revoked.");
        }

        reset.RevokedAt = now;
        await db.SaveChangesAsync(ct);
        var email = await db.Users.AsNoTracking().Where(u => u.Id == reset.UserId).Select(u => u.Email).FirstOrDefaultAsync(ct);
        await audit.WriteAsync(AuditActions.PasswordResetLinkRevoke, email ?? reset.UserId, reset.Id.ToString(), ct);
        return reset.UserId;
    }
}

public sealed record OpenPasswordResetLink(int Id, DateTimeOffset ExpiresAt);
