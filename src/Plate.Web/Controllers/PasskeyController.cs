using Plate.Web.Data;
using Plate.Web.Features;
using Plate.Web.Features.Localization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.WebUtilities;

namespace Plate.Web.Controllers;

public record PasskeyCredential(string? Credential, string? ReturnUrl);

public record PasskeyPassword(string? Password);

/// <summary>
/// Passkey (Face ID / Touch ID) registration and sign-in through ASP.NET Core Identity. The browser side is
/// wwwroot/js/passkey.js. Sign-in is usernameless, so the request options never name an account.
/// </summary>
public class PasskeyController(SignInManager<AppUser> signIn, UserManager<AppUser> users, ILogger<PasskeyController> logger) : Controller
{
    /// <summary>
    /// The start of adding a passkey, which needs the account's password: a passkey signs in and opens the admin area
    /// by itself, so someone with a signed-in phone in their hand must not be able to add one of their own. The
    /// protected state this answers with is what <see cref="Register"/> can't do without.
    /// </summary>
    [HttpPost("account/passkey/creation-options")]
    [EnableRateLimiting(RateLimits.PasskeyCreationOptions)]
    public async Task<IActionResult> CreationOptions([FromBody] PasskeyPassword? body)
    {
        var user = await users.GetUserAsync(User) ?? throw new NotFoundException();
        if (!await users.CheckPasswordAsync(user, body?.Password ?? ""))
        {
            logger.LogWarning("Passkey not added, wrong password: user {UserId} from {Ip}", user.Id, HttpContext.Connection.RemoteIpAddress);
            throw new ValidationException("The current password is wrong.");
        }

        var name = await users.GetUserNameAsync(user) ?? "Gym";
        var options = await signIn.MakePasskeyCreationOptionsAsync(new PasskeyUserEntity
        {
            Id = await users.GetUserIdAsync(user),
            Name = name,
            DisplayName = name,
        });
        return Content(options, "application/json");
    }

    [HttpPost("account/passkey/register")]
    [EnableRateLimiting(RateLimits.Sensitive)]
    public async Task<IActionResult> Register([FromBody] PasskeyCredential? body)
    {
        if (string.IsNullOrWhiteSpace(body?.Credential)) return BadRequest();
        var user = await users.GetUserAsync(User) ?? throw new NotFoundException();
        var attestation = await signIn.PerformPasskeyAttestationAsync(body.Credential);
        if (!attestation.Succeeded)
        {
            logger.LogWarning("Passkey registration failed for {User}: {Reason}", user.UserName, attestation.Failure.Message);
            return BadRequest();
        }

        attestation.Passkey.Name = DeviceName(Request.Headers.UserAgent.ToString());
        var saved = await users.AddOrUpdatePasskeyAsync(user, attestation.Passkey);
        if (!saved.Succeeded)
        {
            return BadRequest();
        }

        logger.LogInformation("Passkey added: user {UserId}", user.Id);
        TempData.Notice("Passkey added.");
        return NoContent();
    }

    [AllowAnonymous]
    [HttpPost("account/passkey/request-options")]
    [EnableRateLimiting(RateLimits.PasskeyOptions)]
    public async Task<IActionResult> RequestOptions() =>
        Content(await signIn.MakePasskeyRequestOptionsAsync(null), "application/json");

    [AllowAnonymous]
    [HttpPost("account/passkey/login")]
    [EnableRateLimiting(RateLimits.Login)]
    public async Task<IActionResult> Login([FromBody] PasskeyCredential? body)
    {
        if (string.IsNullOrWhiteSpace(body?.Credential)) return BadRequest();
        Microsoft.AspNetCore.Identity.SignInResult result;
        try
        {
            // Persistent like a password sign-in: the cookie's OnSigningIn event makes every sign-in persistent.
            result = await signIn.PasskeySignInAsync(body.Credential);
        }
        catch (Exception e) when (e is PasskeyException or System.Text.Json.JsonException or FormatException)
        {
            // Only the type: the message can quote what the browser sent.
            logger.LogWarning("Passkey sign-in threw {ExceptionType}", e.GetType().Name);
            result = Microsoft.AspNetCore.Identity.SignInResult.Failed;
        }

        if (!result.Succeeded)
        {
            logger.LogWarning("Failed passkey sign-in from {Ip}: {Reason}", HttpContext.Connection.RemoteIpAddress,
                result.IsLockedOut ? "locked out" : "assertion failed");
            return result.IsLockedOut ? StatusCode(StatusCodes.Status423Locked) : BadRequest();
        }

        // Signing in also sets HttpContext.User, so the account is known here.
        logger.LogInformation("Signed in with a passkey: user {UserId}", users.GetUserId(User));
        return Json(new { redirect = Url.SafeReturnUrl(body.ReturnUrl) });
    }

    [HttpPost("settings/passkeys/{id}/remove")]
    public async Task<IActionResult> Remove(string id)
    {
        var user = await users.GetUserAsync(User) ?? throw new NotFoundException();
        byte[] credentialId;
        try
        {
            credentialId = WebEncoders.Base64UrlDecode(id);
        }
        catch (FormatException)
        {
            throw new NotFoundException();
        }

        // Only a passkey on the signed-in account can be removed.
        if (await users.GetPasskeyAsync(user, credentialId) is null)
        {
            throw new NotFoundException();
        }

        if (!(await users.RemovePasskeyAsync(user, credentialId)).Succeeded)
        {
            throw new ValidationException("Couldn't remove the passkey. Try again.");
        }

        logger.LogInformation("Passkey removed: user {UserId}", user.Id);
        TempData.Notice("Passkey removed.");
        return Redirect("/settings/security");
    }

    /// <summary>A short label so the list in Settings tells an iPhone from a Mac. Null when unknown; Settings shows a translated "Passkey".</summary>
    internal static string? DeviceName(string userAgent) =>
        userAgent.Contains("iPhone") ? "iPhone"
        : userAgent.Contains("iPad") ? "iPad"
        : userAgent.Contains("Macintosh") ? "Mac"
        : userAgent.Contains("Android") ? "Android"
        : userAgent.Contains("Windows") ? "Windows"
        : null;
}
