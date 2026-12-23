using System.Security.Claims;
using Plate.Web.Features.Admin;

namespace Plate.Web.Data;

/// <summary>The user whose data the DbContext's query filters expose. Null means no user data is visible.</summary>
public interface ICurrentUser
{
    string? UserId { get; }

    /// <summary>Whether the account has the trainer role, which programs and their workouts need (SPEC 14.1).</summary>
    bool IsTrainer { get; }
}

public sealed class HttpCurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    public string? UserId => accessor.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier);
    public bool IsTrainer => accessor.HttpContext?.User.IsInRole(AppRoles.Trainer) == true;
}

/// <summary>For the CLI and tests, where there is no HTTP request.</summary>
public sealed class FixedCurrentUser(string? userId, bool isTrainer = false) : ICurrentUser
{
    public string? UserId { get; } = userId;
    public bool IsTrainer { get; } = isTrainer;
}
