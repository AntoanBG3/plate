using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Plate.Core.Domain;
using Plate.Web.Data;
using Plate.Web.Features.Users;

namespace Plate.Web.Features.Admin;

/// <summary>An account as the admin's form shows it.</summary>
public record EditableUser(string Id, string Name, string Email);

/// <summary>
/// Changes another account's name and email from the admin area (SPEC 12). A Dev account is never reached from here:
/// like its password and its role, it is changed over SSH only, so a stolen admin session can't take another one over.
/// </summary>
public class UserEditor(AppDbContext db, UserManager<AppUser> users, AdminAuditLog audit)
{
    /// <summary>The account's current name and email, for the form.</summary>
    public async Task<EditableUser> GetAsync(string id, CancellationToken ct)
    {
        var user = await FindAsync(id);
        var name = await Profile(id).Select(p => p.DisplayName).SingleOrDefaultAsync(ct);
        return new EditableUser(user.Id, name ?? "", user.Email ?? "");
    }

    /// <summary>The account behind an id, or not found when it doesn't exist or is a Dev account.</summary>
    public async Task<AppUser> FindAsync(string id)
    {
        var user = await users.FindByIdAsync(id) ?? throw new NotFoundException("Account not found.");
        return await users.IsInRoleAsync(user, AdminPolicy.Role) ? throw new NotFoundException("Account not found.") : user;
    }

    /// <summary>The email is also what the person signs in with, so it changes there too; the password stays.</summary>
    public async Task UpdateAsync(string id, string? name, string? email, CancellationToken ct)
    {
        var user = await FindAsync(id);
        name = name?.Trim() ?? "";
        email = email?.Trim() ?? "";
        if (name.Length is 0 or > ProfileLimits.MaxNameLength)
        {
            throw new ValidationException(UserCreator.NameLength);
        }

        if (email.Length > UserCreator.MaxEmailLength)
        {
            throw new ValidationException(UserCreator.InvalidEmail);
        }

        var before = await GetAsync(id, ct);
        if (before.Name == name && before.Email == email)
        {
            return;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await Profile(id).ExecuteUpdateAsync(p => p.SetProperty(x => x.DisplayName, name), ct);
        user.Email = user.UserName = email;
        var result = await users.UpdateAsync(user);
        if (!result.Succeeded)
        {
            throw new ValidationException(UserCreator.Message(result.Errors.First()));
        }

        await audit.WriteAsync(AuditActions.UserUpdate, email, $"was {before.Name}, {before.Email}", ct);
        await transaction.CommitAsync(ct);
    }

    private IQueryable<UserProfile> Profile(string id) => db.Profiles.IgnoreQueryFilters().Where(p => p.UserId == id);
}
