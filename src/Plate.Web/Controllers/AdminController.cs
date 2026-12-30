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

/// <summary>The admin area's System place and the audit log (SPEC 12). Admin views are English only.</summary>
[Route("admin")]
[Authorize(Policy = AdminPolicy.Name)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class AdminController(
    UserManager<AppUser> users,
    FeedbackAdmin feedback,
    AdminAuditLog audit,
    AppDbContext db,
    TimeProvider time) : Controller
{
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
