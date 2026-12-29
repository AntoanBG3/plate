using Plate.Web.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Identity;

namespace Plate.Web.Features.Admin;

/// <summary>
/// Who may use the admin area (SPEC 12): a signed-in account with the Dev role, through Cloudflare Access, and for
/// everything but the unlock page itself, with a passkey unlock. Anything short of the role is a 404.
/// </summary>
public static class AdminPolicy
{
    /// <summary>Every admin page: role, Access and an unlock.</summary>
    public const string Name = "Admin";

    /// <summary>The unlock page: role and Access.</summary>
    public const string Unlock = "AdminUnlock";

    /// <summary>
    /// Besides the controller's own policy, a passkey used within the last 10 minutes: for actions that could take over
    /// an account or the key, or carry data away. A form or link to one has <c>data-passkey="confirmed"</c>, so
    /// passkey.js asks at the tap. AdminAccessTests lists which actions have it.
    /// </summary>
    public const string Confirmed = "AdminConfirmed";

    public const string Role = "Dev";

    public static void Add(AuthorizationOptions o)
    {
        o.AddPolicy(Name, p => p.RequireAuthenticatedUser().AddRequirements(new AdminRequirement(AdminGate.Unlocked)));
        o.AddPolicy(Unlock, p => p.RequireAuthenticatedUser().AddRequirements(new AdminRequirement(AdminGate.Role)));
        o.AddPolicy(Confirmed, p => p.RequireAuthenticatedUser().AddRequirements(new AdminRequirement(AdminGate.Confirmed)));
    }
}

public enum AdminGate
{
    /// <summary>The role and Cloudflare Access.</summary>
    Role,

    /// <summary>An unlock as well.</summary>
    Unlocked,

    /// <summary>An unlock whose passkey was used within the last 10 minutes.</summary>
    Confirmed,
}

public sealed record AdminRequirement(AdminGate Gate) : IAuthorizationRequirement;

public sealed class AdminHandler(UserManager<AppUser> users, CloudflareAccess access, IHttpContextAccessor accessor, TimeProvider time)
    : AuthorizationHandler<AdminRequirement>
{
    public const string Locked = "locked";
    private const string Hidden = "hidden";

    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, AdminRequirement requirement)
    {
        // Not signed in: the policy's authenticated-user requirement fails too, and the user is sent to log in.
        if (context.User.Identity?.IsAuthenticated != true || accessor.HttpContext is not { } http)
        {
            return;
        }

        // The role claim is checked first so other accounts cost no query; the database then has the final say, since
        // the claim can be up to five minutes old after a revoke.
        if (!context.User.IsInRole(AdminPolicy.Role) || await users.GetUserAsync(context.User) is not { } user || !await users.IsInRoleAsync(user, AdminPolicy.Role))
        {
            context.Fail(new AuthorizationFailureReason(this, Hidden));
            return;
        }

        if (!await access.VerifyAsync(http.Request, user.Email, http.RequestAborted))
        {
            context.Fail(new AuthorizationFailureReason(this, Hidden));
            return;
        }

        if (requirement.Gate != AdminGate.Role)
        {
            var now = time.GetUtcNow();
            var unlock = await AdminUnlock.ReadAsync(http, user.Id, await users.GetSecurityStampAsync(user), now);
            if (unlock is null || (requirement.Gate == AdminGate.Confirmed && !unlock.IsConfirmed(now)))
            {
                context.Fail(new AuthorizationFailureReason(this, Locked));
                return;
            }

            AdminUnlock.SetCurrent(http, unlock);
        }

        context.Succeed(requirement);
    }
}

/// <summary>Turns an admin policy's "forbidden" into a 404, or into the unlock page for a Dev account that has to use its passkey.</summary>
public sealed class AdminResultHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler fallback = new();

    public async Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult result)
    {
        if (!result.Forbidden || !policy.Requirements.OfType<AdminRequirement>().Any())
        {
            await fallback.HandleAsync(next, context, policy, result);
            return;
        }

        if (result.AuthorizationFailure?.FailureReasons.Any(r => r.Message == AdminHandler.Locked) == true)
        {
            // An action has no page to come back to: the one it was asked from is shown again instead.
            var isPage = HttpMethods.IsGet(context.Request.Method)
                && !policy.Requirements.OfType<AdminRequirement>().Any(r => r.Gate == AdminGate.Confirmed);
            var unlock = "/admin/unlock?returnUrl=" + Uri.EscapeDataString(isPage
                ? context.Request.Path + context.Request.QueryString
                : AskedFrom(context.Request));
            if (context.Request.Headers.ContainsKey("HX-Request"))
            {
                context.Response.Headers["HX-Redirect"] = unlock;
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            }
            else
            {
                context.Response.Redirect(unlock);
            }

            return;
        }

        context.Response.StatusCode = StatusCodes.Status404NotFound;
    }

    private static string AskedFrom(HttpRequest request) =>
        Uri.TryCreate(request.Headers.Referer, UriKind.Absolute, out var from)
        && string.Equals(from.Authority, request.Host.Value, StringComparison.OrdinalIgnoreCase)
        && from.AbsolutePath.StartsWith("/admin/", StringComparison.Ordinal)
        && from.AbsolutePath != "/admin/unlock"
            ? from.PathAndQuery
            : "/admin";
}
