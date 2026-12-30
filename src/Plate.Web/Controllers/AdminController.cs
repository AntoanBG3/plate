using System.Security.Claims;
using Plate.Web.Data;
using Plate.Web.Features;
using Plate.Web.Features.Admin;
using Plate.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Controllers;

/// <summary>The admin area's System place, the app's use and the audit log (SPEC 12). Admin views are English only.</summary>
[Route("admin")]
[Authorize(Policy = AdminPolicy.Name)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class AdminController(
    UserManager<AppUser> users,
    SystemAdmin system,
    UsageAdmin usage,
    AdminTime times,
    AdminAuditLog audit,
    AppDbContext db,
    TimeProvider time) : Controller
{
    [HttpGet("system")]
    public async Task<IActionResult> System(CancellationToken ct)
    {
        ViewData["List"] = await system.ListAsync(null, ct);
        return View();
    }

    [HttpPost("lock")]
    public async Task<IActionResult> Lock(CancellationToken ct)
    {
        var user = await users.GetUserAsync(User) ?? throw new NotFoundException();
        await AdminUnlock.LockAsync(HttpContext, users, user, time.GetUtcNow());
        await audit.WriteAsync(AuditActions.Lock, null, null, ct);
        return Redirect("/settings");
    }

    [HttpGet("usage")]
    public async Task<IActionResult> Usage(CancellationToken ct)
    {
        ViewData["List"] = await system.ListAsync("usage", ct);
        return View(await usage.ReadAsync(ct));
    }

    [HttpGet("services")]
    public async Task<IActionResult> Services(CancellationToken ct)
    {
        ViewData["List"] = await system.ListAsync("services", ct);
        return View(await usage.ServicesAsync(ct));
    }

    [HttpGet("audit")]
    public async Task<IActionResult> Audit(bool all, CancellationToken ct)
    {
        ViewData["List"] = await system.ListAsync("audit", ct);
        var entries = await audit.RecentAsync(DateTimeOffset.MinValue, 200, ct, changesOnly: !all);
        var ids = entries.Select(e => e.UserId).OfType<string>().Distinct().ToList();
        var emails = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Email, ct);
        var me = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var days = new List<AdminAuditDay>();
        var rows = new List<AdminAuditRow>();
        foreach (var e in entries)
        {
            var day = await times.DayOfAsync(e.At);
            if (days.Count == 0 || days[^1].Day != day)
            {
                days.Add(new AdminAuditDay(day, rows = []));
            }

            rows.Add(new AdminAuditRow(e, e.Via == AdminVia.Cli ? "over SSH" : e.UserId == me ? "you" : (e.UserId is { } id ? emails.GetValueOrDefault(id) : null) ?? "web"));
        }

        return View(new AdminAuditPage(all, days));
    }
}
