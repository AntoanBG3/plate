using Microsoft.EntityFrameworkCore;
using Plate.Web.Data;

namespace Plate.Web.Features.Admin;

/// <summary>How the accounts are sorted.</summary>
public enum UserSort
{
    Email,
    Name,
    LatestReport,
}

/// <summary>Which accounts are shown.</summary>
public enum UserRoleFilter
{
    Trainers,
    Administrators,
}

/// <summary>What the list of accounts shows; a null filter lets everything through.</summary>
public record UserQuery(string? Q = null, UserRoleFilter? Role = null, UserSort Sort = UserSort.Email);

/// <summary>An account in the list.</summary>
/// <param name="InviteNote">Null for an account that wasn't made with an invite; empty for an invite without a note.</param>
public record AdminUserRow(string Id, string Name, string Email, bool Dev, bool Trainer, int Passkeys, DateTimeOffset? LastReport, string? InviteNote,
    OpenPasswordResetLink? OpenReset = null);

/// <summary>The accounts of the admin area's Users page (SPEC 14.6).</summary>
public class UserList(AppDbContext db, PasswordResetAdmin resets)
{
    public const int PageSize = 25;

    /// <summary>A page of the accounts. Every word of the search has to be in the name or the email.</summary>
    public async Task<Paged<AdminUserRow>> ListAsync(UserQuery query, int page, CancellationToken ct)
    {
        // The filters of the tables would show only the administrator's own profile and reports.
        var accounts = db.Users.IgnoreQueryFilters().AsNoTracking().Select(u => new
        {
            u.Id,
            Email = u.Email ?? "",
            Name = db.Profiles.Where(p => p.UserId == u.Id).Select(p => p.DisplayName).FirstOrDefault() ?? "?",
            Dev = db.UserRoles.Any(r => r.UserId == u.Id && db.Roles.Any(x => x.Id == r.RoleId && x.Name == AppRoles.Dev)),
            Trainer = db.UserRoles.Any(r => r.UserId == u.Id && db.Roles.Any(x => x.Id == r.RoleId && x.Name == AppRoles.Trainer)),
            Passkeys = db.UserPasskeys.Count(p => p.UserId == u.Id),
            LastReport = db.Feedback.Where(f => f.UserId == u.Id).Max(f => (DateTimeOffset?)f.CreatedAt),
            InviteNote = db.Invites.Where(i => i.RedeemedByUserId == u.Id).Select(i => i.Note ?? "").FirstOrDefault(),
        });
        foreach (var word in SearchText.Words(query.Q))
        {
            var inside = $"%{word}%";
            accounts = accounts.Where(a => EF.Functions.ILike(a.Name, inside, SearchText.Escape) || EF.Functions.ILike(a.Email, inside, SearchText.Escape));
        }

        accounts = query.Role switch
        {
            UserRoleFilter.Trainers => accounts.Where(a => a.Trainer),
            UserRoleFilter.Administrators => accounts.Where(a => a.Dev),
            _ => accounts,
        };
        accounts = query.Sort switch
        {
            UserSort.Name => accounts.OrderBy(a => a.Name).ThenBy(a => a.Id),
            UserSort.LatestReport => accounts.OrderBy(a => a.LastReport == null).ThenByDescending(a => a.LastReport).ThenBy(a => a.Id),
            _ => accounts.OrderBy(a => a.Email).ThenBy(a => a.Id),
        };

        var shown = await accounts.PageAsync(page, PageSize, ct);
        var openResets = await resets.OpenByUserAsync(ct);
        return new Paged<AdminUserRow>(
            shown.Items.Select(a => new AdminUserRow(a.Id, a.Name, a.Email, a.Dev, a.Trainer, a.Passkeys, a.LastReport, a.InviteNote, openResets.GetValueOrDefault(a.Id))).ToList(),
            shown.Total, shown.Number, shown.Size);
    }
}
