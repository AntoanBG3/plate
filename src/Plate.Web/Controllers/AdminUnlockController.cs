using Plate.Web.Data;
using Plate.Web.Features;
using Plate.Web.Features.Admin;
using Plate.Web.Features.Feedback;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

using Plate.Web.ViewModels;

namespace Plate.Web.Controllers;

/// <summary>
/// The admin area's passkey unlock (SPEC 12). Its own controller because its policy asks for the role and Cloudflare
/// Access but not for an unlock; policies on a controller and its actions add up, and [AllowAnonymous] would skip both.
/// </summary>
[Route("admin")]
[Authorize(Policy = AdminPolicy.Unlock)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class AdminUnlockController(
    UserManager<AppUser> users,
    SignInManager<AppUser> signIn,
    AppDbContext db,
    AdminAuditLog audit,
    FeedbackNotifier notifier,
    TimeProvider time,
    ILogger<AdminUnlockController> log) : Controller
{
    [HttpGet("unlock")]
    public async Task<IActionResult> Unlock(string? returnUrl)
    {
        var user = await users.GetUserAsync(User);
        var hasPasskey = user is not null && (await users.GetPasskeysAsync(user)).Count > 0;
        return View(new AdminUnlockViewModel(SafeAdminUrl(returnUrl), hasPasskey));
    }

    /// <summary>
    /// What the browser asks the passkey with. 204 when none is needed: with <paramref name="unless"/> "unlocked" while
    /// the area is open, with "confirmed" while a passkey used lately still counts, with a minute left to send what it
    /// was asked for. 409 for an account without a passkey; the unlock page says what to do then.
    /// </summary>
    [HttpPost("unlock/options")]
    [EnableRateLimiting(RateLimits.AdminUnlock)]
    public async Task<IActionResult> UnlockOptions(string? unless)
    {
        var user = await users.GetUserAsync(User) ?? throw new NotFoundException();
        var now = time.GetUtcNow();
        if (unless is not null
            && await AdminUnlock.ReadAsync(HttpContext, users, user, now) is { } unlock
            && (unless == "unlocked" || (unless == "confirmed" && unlock.IsConfirmed(now, TimeSpan.FromMinutes(1)))))
        {
            return NoContent();
        }

        if ((await users.GetPasskeysAsync(user)).Count == 0) return Conflict();
        // Scoped to this account's own passkeys, so another account's passkey can't even be offered.
        return Content(await signIn.MakePasskeyRequestOptionsAsync(user), "application/json");
    }

    [HttpPost("unlock")]
    [EnableRateLimiting(RateLimits.AdminUnlock)]
    public async Task<IActionResult> UnlockWithPasskey([FromBody] Controllers.PasskeyCredential? body, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(body?.Credential)) return BadRequest();
        var user = await users.GetUserAsync(User) ?? throw new NotFoundException();
        PasskeyAssertionResult<AppUser> result;
        try
        {
            result = await signIn.PerformPasskeyAssertionAsync(body.Credential);
        }
        catch (Exception e) when (e is PasskeyException or System.Text.Json.JsonException or FormatException)
        {
            result = PasskeyAssertionResult.Fail<AppUser>(new PasskeyException("The credential could not be read."));
        }

        // The passkey must belong to the signed-in account and have checked the person (Face ID, Touch ID or PIN).
        if (!result.Succeeded || result.User is null || result.User.Id != user.Id || !result.Passkey.IsUserVerified)
        {
            var reason = result.Succeeded ? "another account's passkey, or no user verification" : result.Failure?.Message;
            log.LogWarning("Failed admin unlock for {User} from {Ip}: {Reason}", user.UserName, HttpContext.Connection.RemoteIpAddress, reason);
            await audit.WriteAsync(AuditActions.UnlockFailed, null, reason, ct);
            return BadRequest();
        }

        if (!await RememberUseAsync(user, result.Passkey, ct))
        {
            await audit.WriteAsync(AuditActions.UnlockFailed, null, "the account changed at the same moment", ct);
            return BadRequest();
        }

        var wasOpen = await AdminUnlock.ReadAsync(HttpContext, users, user, time.GetUtcNow()) is not null;
        await AdminUnlock.SignInAsync(HttpContext, user.Id, await users.GetSecurityStampAsync(user), time.GetUtcNow());
        var device = PasskeyController.DeviceName(Request.Headers.UserAgent.ToString()) ?? "an unknown device";
        await audit.WriteAsync(AuditActions.Unlock, null, wasOpen ? $"{device}, asked again" : device, ct);
        // Asked again while open: the area was already announced, and what it was asked for has its own audit row.
        if (!wasOpen) notifier.EnqueueText($"Plate admin unlocked by {user.Email} on {device} from {HttpContext.Connection.RemoteIpAddress}. If this wasn't you, run: role revoke dev --email {user.Email}");
        return Json(new { redirect = SafeAdminUrl(body.ReturnUrl) });
    }

    /// <summary>
    /// Keeps the passkey's signature counter current, as a sign-in does. An account saved at the same moment, by an unlock
    /// in another tab say, refuses this save, and what it left behind would fail the next save too. So it is dropped, the
    /// account read again and everything that allows the unlock checked again. False when that no longer holds: the
    /// password changed, the role was taken away, the passkey was removed, or a use of it as late as this one is stored.
    /// Only a stored passkey is changed here, where Identity's own save would add back one just removed.
    /// </summary>
    private async Task<bool> RememberUseAsync(AppUser user, UserPasskeyInfo used, CancellationToken ct)
    {
        AppUser? now = user;
        for (var tries = 0; tries < 3; tries++)
        {
            if (now is null || now.SecurityStamp != user.SecurityStamp || !await users.IsInRoleAsync(now, AdminPolicy.Role)
                || await db.Set<IdentityUserPasskey<string>>().SingleOrDefaultAsync(p => p.UserId == user.Id && p.CredentialId == used.CredentialId, ct) is not { } stored
                || !IsLater(used.SignCount, stored.Data.SignCount))
            {
                return false;
            }

            stored.Data.SignCount = used.SignCount;
            stored.Data.IsBackedUp = used.IsBackedUp;
            stored.Data.IsUserVerified = used.IsUserVerified;
            if ((await users.UpdateAsync(now)).Succeeded)
            {
                return true;
            }

            db.ChangeTracker.Clear();
            now = await users.FindByIdAsync(user.Id);
        }

        return false;

        // Passkeys that are shared between devices don't count and always say 0.
        static bool IsLater(uint used, uint stored) => used > stored || (used == 0 && stored == 0);
    }

    private string SafeAdminUrl(string? returnUrl) =>
        Url.IsLocalUrl(returnUrl) && AdminUnlock.IsPage(returnUrl) ? returnUrl! : "/admin";
}
