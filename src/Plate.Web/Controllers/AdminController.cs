using System.Security.Claims;
using Plate.Web.Data;
using Plate.Web.Features;
using Plate.Web.Features.Admin;
using Plate.Web.Features.Feedback;
using Plate.Web.Features.Localization;
using Plate.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Controllers;

/// <summary>The admin area's People and System places and the audit log (SPEC 12). Admin views are English only.</summary>
[Route("admin")]
[Authorize(Policy = AdminPolicy.Name)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class AdminController(
    UserManager<AppUser> users,
    FeedbackAdmin feedback,
    PasswordResetAdmin resets,
    UserEditor editor,
    UserDeleter deleter,
    AdminAuditLog audit,
    AppDbContext db,
    TimeProvider time) : Controller
{
    private const string PeopleUrl = "/admin/people";

    [HttpGet("system")]
    public async Task<IActionResult> System(CancellationToken ct) => View(await feedback.SystemAsync(HttpContext, time.GetUtcNow(), ct));

    [HttpPost("lock")]
    public async Task<IActionResult> Lock(CancellationToken ct)
    {
        var user = await users.GetUserAsync(User) ?? throw new NotFoundException();
        await AdminUnlock.LockAsync(HttpContext, users, user, time.GetUtcNow());
        await audit.WriteAsync(AuditActions.Lock, null, null, ct);
        return Redirect("/settings");
    }

    [HttpGet("people")]
    public async Task<IActionResult> Users(CancellationToken ct) => View(await UsersPageAsync(null, ct));

    /// <summary>The list's earlier address, and the one a reload asks for after a reset link was made.</summary>
    [HttpGet("users")]
    [HttpGet("users/{id}/reset-link")]
    public IActionResult OldUsers() => Redirect(PeopleUrl);

    /// <summary>Renders the page with the new reset link instead of redirecting, so the token never passes through TempData.</summary>
    [HttpPost("users/{id}/reset-link")]
    [Authorize(Policy = AdminPolicy.Confirmed)]
    [EnableRateLimiting(RateLimits.Admin)]
    public async Task<IActionResult> CreateResetLink(string id, CancellationToken ct)
    {
        var (reset, token, target) = await resets.CreateAsync(User.FindFirstValue(ClaimTypes.NameIdentifier), id, ct);
        var name = await db.Profiles.IgnoreQueryFilters().AsNoTracking()
            .Where(p => p.UserId == target.Id).Select(p => p.DisplayName).FirstOrDefaultAsync(ct) ?? target.Email ?? "?";
        var created = new NewPasswordReset(reset.Id, name, target.Email ?? "", $"{Request.Scheme}://{Request.Host}/reset/{token}", reset.ExpiresAt);
        return View(nameof(Users), await UsersPageAsync(created, ct));
    }

    [HttpPost("users/reset-links/{id:int}/revoke")]
    [EnableRateLimiting(RateLimits.Admin)]
    public async Task<IActionResult> RevokeResetLink(int id, CancellationToken ct)
    {
        await resets.RevokeAsync(id, ct);
        TempData.Notice(new Core.Text.LocalText("Reset link revoked."));
        return Redirect(PeopleUrl);
    }

    [HttpGet("users/{id}")]
    public async Task<IActionResult> EditUser(string id, CancellationToken ct)
    {
        var user = await editor.GetAsync(id, ct);
        ViewData["List"] = new AdminList("_Accounts", await UsersPageAsync(null, ct), id);
        return View("User", user);
    }

    [HttpPost("users/{id}")]
    [Authorize(Policy = AdminPolicy.Confirmed)]
    [EnableRateLimiting(RateLimits.Admin)]
    public async Task<IActionResult> UpdateUser(string id, string? name, string? email, CancellationToken ct)
    {
        await editor.UpdateAsync(id, name, email, ct);
        TempData.Notice(new Core.Text.LocalText("Account saved."));
        return Redirect(PeopleUrl);
    }

    /// <summary>Deletes an account and all its data once its email is typed again, as <c>delete-user</c> asks for it.</summary>
    [HttpPost("users/{id}/delete")]
    [Authorize(Policy = AdminPolicy.Confirmed)]
    [EnableRateLimiting(RateLimits.Admin)]
    public async Task<IActionResult> DeleteUser(string id, string? email, CancellationToken ct)
    {
        var user = await editor.FindAsync(id);
        if (!string.Equals(email?.Trim(), user.Email, StringComparison.OrdinalIgnoreCase))
        {
            throw new ValidationException("That isn't this account's email.");
        }

        await deleter.DeleteAsync(user, ct);
        TempData.Notice(new Core.Text.LocalText("Account deleted."));
        return Redirect(PeopleUrl);
    }

    private async Task<AdminUsersPage> UsersPageAsync(NewPasswordReset? created, CancellationToken ct)
    {
        var devs = (await users.GetUsersInRoleAsync(AdminPolicy.Role)).Select(u => u.Id).ToHashSet();
        var accounts = await db.Users.AsNoTracking().OrderBy(u => u.Email).Select(u => new { u.Id, u.Email }).ToListAsync(ct);
        var profiles = await db.Profiles.IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(p => p.UserId, ct);
        var passkeys = await db.UserPasskeys.AsNoTracking().GroupBy(p => p.UserId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var lastReport = await db.Feedback.IgnoreQueryFilters().AsNoTracking().GroupBy(f => f.UserId).Select(g => new { g.Key, Last = g.Max(f => f.CreatedAt) })
            .ToDictionaryAsync(x => x.Key, x => (DateTimeOffset?)x.Last, ct);
        var inviteNotes = await db.Invites.AsNoTracking().Where(i => i.RedeemedByUserId != null)
            .ToDictionaryAsync(i => i.RedeemedByUserId!, i => i.Note ?? "(no note)", ct);
        var openResets = await resets.OpenByUserAsync(ct);
        return new AdminUsersPage(accounts.Select(a => new AdminUserRow(
            a.Id,
            profiles.TryGetValue(a.Id, out var p) ? p.DisplayName : "?",
            a.Email ?? "",
            devs.Contains(a.Id),
            passkeys.GetValueOrDefault(a.Id),
            lastReport.GetValueOrDefault(a.Id),
            inviteNotes.GetValueOrDefault(a.Id),
            openResets.GetValueOrDefault(a.Id))).ToList(), created);
    }

    [HttpGet("audit")]
    public async Task<IActionResult> Audit(CancellationToken ct)
    {
        var entries = await audit.RecentAsync(DateTimeOffset.MinValue, 200, ct);
        var ids = entries.Select(e => e.UserId).OfType<string>().Distinct().ToList();
        ViewData["List"] = new AdminList(AdminSystemReport.List, await feedback.SystemAsync(HttpContext, time.GetUtcNow(), ct), "audit");
        var emails = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Email ?? "?", ct);
        return View(entries.Select(e => new AdminAuditRow(e, e.UserId is { } id ? emails.GetValueOrDefault(id) : null)).ToList());
    }
}
