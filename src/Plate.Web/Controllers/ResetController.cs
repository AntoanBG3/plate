using Plate.Core.Text;
using Plate.Web.Data;
using Plate.Web.Features;
using Plate.Web.Features.Localization;
using Plate.Web.Features.Users;
using Plate.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.RateLimiting;

namespace Plate.Web.Controllers;

/// <summary>Keeps single-use token pages out of search indexes and Referer headers.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
internal sealed class NoIndexNoReferrerAttribute : ActionFilterAttribute
{
    public override void OnActionExecuting(ActionExecutingContext context)
    {
        context.HttpContext.Response.Headers["X-Robots-Tag"] = "noindex";
        context.HttpContext.Response.Headers["Referrer-Policy"] = "no-referrer";
        base.OnActionExecuting(context);
    }
}

/// <summary>Resetting a password from a single-use link made in the admin area (SPEC 9 and 12).</summary>
[Route("reset")]
[AllowAnonymous]
[EnableRateLimiting(RateLimits.Reset)]
[LanguageFromRequest]
[NoIndexNoReferrer]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class ResetController(PasswordResetService resets, SignInManager<AppUser> signIn, ILogger<ResetController> logger) : Controller
{
    [HttpGet("{token}")]
    public async Task<IActionResult> Index(string token, CancellationToken ct)
    {
        var (state, email) = await StateAsync(token, ct);
        return View(new ResetViewModel(token, state, HttpContext.Preferences().Language, email));
    }

    [HttpPost("{token}")]
    public async Task<IActionResult> Index(string token, string? password, CancellationToken ct)
    {
        var language = HttpContext.Preferences().Language;
        var (state, email) = await StateAsync(token, ct);
        if (state != TokenPageState.Form)
        {
            return View(new ResetViewModel(token, state, language));
        }

        var result = await resets.RedeemAsync(token, password ?? "", ct);
        switch (result.Status)
        {
            case PasswordResetRedemptionStatus.Redeemed:
                await signIn.SignInAsync(result.User!, isPersistent: true);
                logger.LogInformation("Password changed and signed in with a reset link: user {UserId}", result.User!.Id);
                TempData.Notice(new LocalText("Password changed. Other devices will be signed out."));
                return Redirect("/");
            case PasswordResetRedemptionStatus.Failed:
                return View(new ResetViewModel(token, TokenPageState.Form, language, result.Email ?? email, result.Errors));
            default:
                // Used up, revoked or expired between the check and the claim.
                return View(new ResetViewModel(token, TokenPageState.Invalid, language));
        }
    }

    private async Task<(TokenPageState State, string? Email)> StateAsync(string token, CancellationToken ct)
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            return (TokenPageState.SignedIn, null);
        }

        return await resets.FindOpenAsync(token, ct) is { } open
            ? (TokenPageState.Form, open.Email)
            : (TokenPageState.Invalid, null);
    }
}
