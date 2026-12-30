using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Plate.Core.Domain;
using Plate.Web.Features;
using Plate.Web.Features.Admin;
using Plate.Web.Features.Localization;
using Plate.Web.ViewModels;

namespace Plate.Web.Controllers;

/// <summary>The admin area's People: accounts, their reset links, and invites (SPEC 9 and 12). English only, like the rest of the area.</summary>
[Route("admin")]
[Authorize(Policy = AdminPolicy.Name)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class AdminPeopleController(PeopleAdmin people, InviteAdmin invites, PasswordResetAdmin resets, UserEditor editor, UserDeleter deleter) : Controller
{
    private const string ListUrl = "/admin/people";

    private static string PersonUrl(string id) => $"/admin/users/{Uri.EscapeDataString(id)}";

    [HttpGet("people")]
    public async Task<IActionResult> List(CancellationToken ct) => View(await PeopleAsync(ct));

    /// <summary>The list's earlier address.</summary>
    [HttpGet("users")]
    public IActionResult OldList() => Redirect(ListUrl);

    private async Task<AdminPeople> PeopleAsync(CancellationToken ct) => new(await people.ListAsync(ct), await invites.ListAsync(all: false, ct));

    [HttpGet("users/{id}")]
    public Task<IActionResult> Person(string id, CancellationToken ct) => PersonAsync(id, null, ct);

    private async Task<IActionResult> PersonAsync(string id, NewPasswordReset? created, CancellationToken ct)
    {
        var person = await people.GetAsync(id, ct) ?? throw new NotFoundException("Account not found.");
        ViewData["List"] = new AdminList("_People", await PeopleAsync(ct), id);
        return View(nameof(Person), new AdminPerson(person, created));
    }

    [HttpPost("users/{id}")]
    [Authorize(Policy = AdminPolicy.Confirmed)]
    [EnableRateLimiting(RateLimits.Admin)]
    public async Task<IActionResult> Update(string id, string? name, string? email, CancellationToken ct)
    {
        await editor.UpdateAsync(id, name, email, ct);
        TempData.Notice(new Core.Text.LocalText("Account saved."));
        return Redirect(ListUrl);
    }

    /// <summary>Deletes an account and all its data once its email is typed again, as <c>delete-user</c> asks for it.</summary>
    [HttpPost("users/{id}/delete")]
    [Authorize(Policy = AdminPolicy.Confirmed)]
    [EnableRateLimiting(RateLimits.Admin)]
    public async Task<IActionResult> Delete(string id, string? email, CancellationToken ct)
    {
        var user = await editor.FindAsync(id);
        if (!string.Equals(email?.Trim(), user.Email, StringComparison.OrdinalIgnoreCase))
        {
            throw new ValidationException("That isn't this account's email.");
        }

        await deleter.DeleteAsync(user, ct);
        TempData.Notice(new Core.Text.LocalText("Account deleted."));
        return Redirect(ListUrl);
    }

    /// <summary>Renders the page with the new reset link instead of redirecting, so the token never passes through TempData.</summary>
    [HttpPost("users/{id}/reset-link")]
    [Authorize(Policy = AdminPolicy.Confirmed)]
    [EnableRateLimiting(RateLimits.Admin)]
    public async Task<IActionResult> CreateResetLink(string id, CancellationToken ct)
    {
        var (reset, token, _) = await resets.CreateAsync(User.FindFirstValue(ClaimTypes.NameIdentifier), id, ct);
        return await PersonAsync(id, new NewPasswordReset($"{Request.Scheme}://{Request.Host}/reset/{token}", reset.ExpiresAt), ct);
    }

    /// <summary>What a reload asks for after a reset link was made.</summary>
    [HttpGet("users/{id}/reset-link")]
    public IActionResult AfterResetLink(string id) => Redirect(PersonUrl(id));

    [HttpPost("users/reset-links/{id:int}/revoke")]
    [EnableRateLimiting(RateLimits.Admin)]
    public async Task<IActionResult> RevokeResetLink(int id, CancellationToken ct)
    {
        var userId = await resets.RevokeAsync(id, ct);
        TempData.Notice(new Core.Text.LocalText("Reset link revoked."));
        return Redirect(PersonUrl(userId));
    }

    /// <summary>Making an invite, and the ones that were used or have ended. The open ones are in the list.</summary>
    [HttpGet("invites")]
    public Task<IActionResult> Invites(CancellationToken ct) => InvitesAsync(null, ct);

    private async Task<IActionResult> InvitesAsync(NewInvite? created, CancellationToken ct)
    {
        ViewData["List"] = new AdminList("_People", await PeopleAsync(ct), "invites");
        var all = await invites.ListAsync(all: true, ct);
        return View(nameof(Invites), new AdminInvitesPage(all.Count(i => i.Status == InviteStatus.Open), [.. all.Where(i => i.Status != InviteStatus.Open)], created));
    }

    /// <summary>Renders the page with the new link instead of redirecting, so the token never passes through TempData.</summary>
    [HttpPost("invites")]
    [Authorize(Policy = AdminPolicy.Confirmed)]
    [EnableRateLimiting(RateLimits.Admin)]
    public async Task<IActionResult> CreateInvite(string? note, int? days, CancellationToken ct)
    {
        var (invite, token) = await invites.CreateAsync(User.FindFirstValue(ClaimTypes.NameIdentifier), note, days ?? InviteRules.DefaultDays, ct);
        return await InvitesAsync(new NewInvite(invite.Note, $"{Request.Scheme}://{Request.Host}/join/{token}", invite.ExpiresAt), ct);
    }

    [HttpPost("invites/{id:int}/revoke")]
    [EnableRateLimiting(RateLimits.Admin)]
    public async Task<IActionResult> RevokeInvite(int id, CancellationToken ct)
    {
        await invites.RevokeAsync(id, ct);
        TempData.Notice(new Core.Text.LocalText("Invite revoked."));
        return Redirect(ListUrl);
    }
}
