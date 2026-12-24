using System.Security.Claims;
using Plate.Web.Data;
using Plate.Web.Features;
using Plate.Web.Features.Admin;
using Plate.Web.Features.Feedback;
using Plate.Web.Features.Localization;
using Plate.Web.Features.Programs;
using Plate.Web.Integrations;
using Plate.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Controllers;

/// <summary>The admin area's dashboard, users and audit pages (SPEC 12).</summary>
[Route("admin")]
[Authorize(Policy = AdminPolicy.Name)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class AdminController(
    UserManager<AppUser> users,
    FeedbackAdmin feedback,
    OpenRouterSettings openRouter,
    PasswordResetAdmin resets,
    RoleAdmin roles,
    UserEditor editor,
    UserDeleter deleter,
    AdminAuditLog audit,
    TrainerRequests trainerRequests,
    AppDbContext db,
    TimeProvider time) : Controller
{
    [HttpGet("")]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var user = await users.GetUserAsync(User) ?? throw new NotFoundException();
        var models = new List<AiTaskStatus>();
        foreach (var task in Enum.GetValues<AiTask>())
        {
            var model = await openRouter.GetModelAsync(task, ct);
            models.Add(new AiTaskStatus(task, model, null));
        }

        return View(new AdminDashboard(
            await feedback.DigestAsync(time.GetUtcNow().AddDays(-7), ct),
            await openRouter.KeyStatusAsync(ct),
            models,
            await AdminUnlock.ExpiresAsync(HttpContext, user.Id, await users.GetSecurityStampAsync(user), time.GetUtcNow()),
            (await trainerRequests.WaitingAsync(ct)).Count));
    }

    [HttpPost("lock")]
    public async Task<IActionResult> Lock(CancellationToken ct)
    {
        await AdminUnlock.LockAsync(HttpContext);
        await audit.WriteAsync(AuditActions.Lock, null, null, ct);
        return Redirect("/settings");
    }

    [HttpGet("users")]
    public async Task<IActionResult> Users(CancellationToken ct) => View(await UsersPageAsync(null, ct));

    [HttpGet("users/{id}")]
    public async Task<IActionResult> EditUser(string id, CancellationToken ct) => View("User", await editor.GetAsync(id, ct));

    [HttpPost("users/{id}")]
    [EnableRateLimiting(RateLimits.Admin)]
    public async Task<IActionResult> UpdateUser(string id, string? name, string? email, CancellationToken ct)
    {
        await editor.UpdateAsync(id, name, email, ct);
        TempData.Notice(new Core.Text.LocalText("Account saved."));
        return Redirect("/admin/users");
    }

    /// <summary>Deletes an account and all its data, once its email is typed again (SPEC 14.6), as delete-user asks for it.</summary>
    [HttpPost("users/{id}/delete")]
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
        return Redirect("/admin/users");
    }

    /// <summary>Renders the page with the new reset link instead of redirecting, so the token never passes through TempData.</summary>
    [HttpPost("users/{id}/reset-link")]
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
        return Redirect("/admin/users");
    }

    /// <summary>Makes an account a trainer or an ordinary user again (SPEC 14.1). The Dev role stays with the role command.</summary>
    [HttpPost("users/{id}/trainer")]
    [EnableRateLimiting(RateLimits.Admin)]
    public async Task<IActionResult> SetTrainer(string id, bool granted, CancellationToken ct)
    {
        var user = await users.FindByIdAsync(id) ?? throw new NotFoundException();
        await roles.SetAsync(user, AppRoles.Trainer, granted, ct);
        var email = user.Email ?? "?";
        TempData.Notice(granted
            ? new Core.Text.LocalText("{0} is a trainer now. A signed-in phone picks it up within 5 minutes, or at the next sign-in.", email)
            : new Core.Text.LocalText("{0} is no longer a trainer. A signed-in phone loses it within 5 minutes.", email));
        return Redirect("/admin/users");
    }

    /// <summary>Approves a request for the trainer role, or declines it (SPEC 14.13).</summary>
    [HttpPost("users/{id}/trainer-request")]
    [EnableRateLimiting(RateLimits.Admin)]
    public async Task<IActionResult> AnswerTrainerRequest(string id, bool approved, CancellationToken ct)
    {
        var email = await trainerRequests.AnswerAsync(id, approved, ct);
        TempData.Notice(approved
            ? new Core.Text.LocalText("{0} is a trainer now. A signed-in phone picks it up within 5 minutes, or at the next sign-in.", email)
            : new Core.Text.LocalText("The request of {0} is declined.", email));
        return Redirect("/admin/users");
    }

    private async Task<AdminUsersPage> UsersPageAsync(NewPasswordReset? created, CancellationToken ct)
    {
        var devs = (await users.GetUsersInRoleAsync(AppRoles.Dev)).Select(u => u.Id).ToHashSet();
        var trainers = (await users.GetUsersInRoleAsync(AppRoles.Trainer)).Select(u => u.Id).ToHashSet();
        var accounts = await db.Users.AsNoTracking().OrderBy(u => u.Email).Select(u => new { u.Id, u.Email }).ToListAsync(ct);
        var profiles = await db.Profiles.IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(p => p.UserId, ct);
        var passkeys = await db.UserPasskeys.AsNoTracking().GroupBy(p => p.UserId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var lastReport = await db.Feedback.IgnoreQueryFilters().AsNoTracking().GroupBy(f => f.UserId).Select(g => new { g.Key, Last = g.Max(f => f.CreatedAt) })
            .ToDictionaryAsync(x => x.Key, x => (DateTimeOffset?)x.Last, ct);
        var inviteNotes = await db.Invites.AsNoTracking().Where(i => i.RedeemedByUserId != null)
            .ToDictionaryAsync(i => i.RedeemedByUserId!, i => i.Note ?? "", ct);
        var openResets = await resets.OpenByUserAsync(ct);
        return new AdminUsersPage(accounts.Select(a => new AdminUserRow(
            a.Id,
            profiles.TryGetValue(a.Id, out var p) ? p.DisplayName : "?",
            a.Email ?? "",
            devs.Contains(a.Id),
            trainers.Contains(a.Id),
            passkeys.GetValueOrDefault(a.Id),
            lastReport.GetValueOrDefault(a.Id),
            inviteNotes.GetValueOrDefault(a.Id),
            openResets.GetValueOrDefault(a.Id))).ToList(), created, await trainerRequests.WaitingAsync(ct));
    }

    [HttpGet("audit")]
    public async Task<IActionResult> Audit(CancellationToken ct)
    {
        var entries = await audit.RecentAsync(DateTimeOffset.MinValue, 200, ct);
        var ids = entries.Select(e => e.UserId).OfType<string>().Distinct().ToList();
        var emails = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Email ?? "?", ct);
        return View(entries.Select(e => new AdminAuditRow(e, e.UserId is { } id ? emails.GetValueOrDefault(id) : null)).ToList());
    }
}
