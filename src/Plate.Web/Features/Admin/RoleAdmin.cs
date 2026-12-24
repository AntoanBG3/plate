using Plate.Core.Domain;
using Plate.Web.Data;
using Plate.Web.Features.Programs;
using Microsoft.AspNetCore.Identity;

namespace Plate.Web.Features.Admin;

/// <summary>The roles an account can have. Without one it is an ordinary user (SPEC 9).</summary>
public static class AppRoles
{
    /// <summary>The administrator, who opens the admin area (SPEC 12).</summary>
    public const string Dev = AdminPolicy.Role;

    /// <summary>A trainer, who makes programs and assigns them to other accounts (SPEC 14.1).</summary>
    public const string Trainer = "Trainer";

    public static readonly IReadOnlyList<string> All = [Dev, Trainer];
}

/// <summary>Gives an account a role or takes it away, for the role command and the Users page. Every change is audited.</summary>
public class RoleAdmin(UserManager<AppUser> users, RoleManager<IdentityRole> roles, AppDbContext db, AdminAuditLog audit, TimeProvider time)
{
    /// <summary>Does nothing when the account already is as asked.</summary>
    public async Task SetAsync(AppUser user, string role, bool granted, CancellationToken ct)
    {
        if (await users.IsInRoleAsync(user, role) == granted)
        {
            return;
        }

        if (granted && !await roles.RoleExistsAsync(role))
        {
            await roles.CreateAsync(new IdentityRole(role));
        }

        var result = granted ? await users.AddToRoleAsync(user, role) : await users.RemoveFromRoleAsync(user, role);
        if (!result.Succeeded)
        {
            throw new ValidationException(string.Join(" ", result.Errors.Select(e => e.Description)));
        }

        if (granted && role == AppRoles.Trainer)
        {
            // Given from the list of accounts or over SSH, it answers a request that still waits.
            await TrainerRequests.CloseAsync(db, user.Id, TrainerRequestStatus.Approved, time.GetUtcNow(), ct);
        }

        await audit.WriteAsync(granted ? AuditActions.RoleGrant : AuditActions.RoleRevoke, user.Email, role, ct);
    }
}
