using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Plate.Core.Domain;
using Plate.Web.Data;
using Plate.Web.Features.Profile;

namespace Plate.Web.Features.Admin;

/// <summary>An account in the list of People.</summary>
/// <param name="LastActive">The last day it logged, asked or reported something, in the developer's time zone; null when it never did.</param>
public record PersonRow(string Id, string Name, string Email, bool Dev, DateOnly? LastActive, OpenPasswordResetLink? OpenReset);

/// <param name="Invite">The invite the account came from; null for one made over SSH.</param>
public record PersonDetail(PersonRow Row, int Passkeys, int Reports, Invite? Invite);

/// <summary>
/// The accounts, for the admin area's People (SPEC 12). Of what somebody logged only the last day is read, never what it was.
/// Reads ignore the user filters, so this is only for controllers under the admin policy.
/// </summary>
public class PeopleAdmin(AppDbContext db, UserManager<AppUser> users, PasswordResetAdmin resets, UserTime zone)
{
    /// <summary>Every account, the ones active last first.</summary>
    public async Task<List<PersonRow>> ListAsync(CancellationToken ct) => await RowsAsync(null, ct);

    /// <summary>One account, or null when it doesn't exist or is a Dev account: those are changed over SSH only.</summary>
    public async Task<PersonDetail?> GetAsync(string id, CancellationToken ct)
    {
        var row = (await RowsAsync(id, ct)).SingleOrDefault();
        return row is null or { Dev: true } ? null : new PersonDetail(row,
            await db.UserPasskeys.CountAsync(p => p.UserId == id, ct),
            await FeedbackOf(id).CountAsync(ct),
            await db.Invites.AsNoTracking().FirstOrDefaultAsync(i => i.RedeemedByUserId == id, ct));
    }

    private async Task<List<PersonRow>> RowsAsync(string? only, CancellationToken ct)
    {
        var accounts = await db.Users.AsNoTracking().Where(u => only == null || u.Id == only).Select(u => new { u.Id, u.Email }).ToListAsync(ct);
        var devs = (await users.GetUsersInRoleAsync(AdminPolicy.Role)).Select(u => u.Id).ToHashSet();
        var names = await db.Profiles.IgnoreQueryFilters().Where(p => only == null || p.UserId == only).ToDictionaryAsync(p => p.UserId, p => p.DisplayName, ct);
        var active = await LastActiveAsync(only, ct);
        var openResets = await resets.OpenByUserAsync(ct);
        return [.. accounts
            .Select(a => new PersonRow(a.Id, names.GetValueOrDefault(a.Id, "?"), a.Email ?? "", devs.Contains(a.Id),
                active.TryGetValue(a.Id, out var day) ? day : null, openResets.GetValueOrDefault(a.Id)))
            .OrderByDescending(r => r.LastActive ?? DateOnly.MinValue).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.Id, StringComparer.Ordinal)];
    }

    /// <summary>
    /// Nothing records a visit, so this is the last thing an account added: a food, a set, a weigh-in, a question to a model or
    /// a report. What was deleted since counts, as the person was there.
    /// </summary>
    private async Task<Dictionary<string, DateOnly>> LastActiveAsync(string? only, CancellationToken ct)
    {
        List<KeyValuePair<string, DateTimeOffset>> times =
        [
            .. await db.FoodLog.IgnoreQueryFilters().Where(e => only == null || e.UserId == only)
                .GroupBy(e => e.UserId).Select(g => new KeyValuePair<string, DateTimeOffset>(g.Key, g.Max(e => e.CreatedAt))).ToListAsync(ct),
            .. await db.Sets.IgnoreQueryFilters().Where(s => only == null || s.SessionExercise.Session.UserId == only)
                .GroupBy(s => s.SessionExercise.Session.UserId).Select(g => new KeyValuePair<string, DateTimeOffset>(g.Key, g.Max(s => s.CompletedAt))).ToListAsync(ct),
            .. await db.AiCalls.IgnoreQueryFilters().Where(c => only == null || c.UserId == only)
                .GroupBy(c => c.UserId).Select(g => new KeyValuePair<string, DateTimeOffset>(g.Key, g.Max(c => c.At))).ToListAsync(ct),
            .. await FeedbackOf(only).GroupBy(f => f.UserId).Select(g => new KeyValuePair<string, DateTimeOffset>(g.Key, g.Max(f => f.CreatedAt))).ToListAsync(ct),
        ];
        var days = await db.Bodyweights.IgnoreQueryFilters().Where(b => only == null || b.UserId == only)
            .GroupBy(b => b.UserId).Select(g => new { g.Key, Day = g.Max(b => b.Date) }).ToDictionaryAsync(x => x.Key, x => x.Day, ct);
        foreach (var (id, at) in times)
        {
            var day = DateOnly.FromDateTime((await zone.LocalAsync(at)).DateTime);
            days[id] = days.TryGetValue(id, out var known) && known > day ? known : day;
        }

        return days;
    }

    private IQueryable<Core.Domain.Feedback> FeedbackOf(string? only) => db.Feedback.IgnoreQueryFilters().Where(f => only == null || f.UserId == only);
}
