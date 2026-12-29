using Plate.Web.Data;
using Plate.Web.Features;
using Plate.Web.Features.Profile;
using Plate.Web.Features.Push;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Plate.Web.Controllers;

/// <summary>What <c>push.js</c> and the rest timer call (SPEC 6.9).</summary>
[Route("push")]
[EnableRateLimiting(RateLimits.Push)]
public class PushController(PushSubscriptions subscriptions, RestAlerts rests, ProfileService profiles, ICurrentUser currentUser) : Controller
{
    [HttpPost("subscribe")]
    public async Task<IActionResult> Subscribe(string? endpoint, string? p256dh, string? auth, CancellationToken ct)
    {
        await subscriptions.AddAsync(endpoint ?? "", p256dh ?? "", auth ?? "", ct);
        return NoContent();
    }

    [HttpPost("unsubscribe")]
    public async Task<IActionResult> Unsubscribe(string? endpoint, CancellationToken ct)
    {
        await subscriptions.RemoveAsync(endpoint ?? "", ct);
        return NoContent();
    }

    [HttpPost("test")]
    public async Task<IActionResult> Test(string? endpoint, CancellationToken ct)
    {
        await subscriptions.TestAsync(endpoint ?? "", ct);
        return NoContent();
    }

    /// <summary>A rest that ends in <paramref name="seconds"/>, or none when it was skipped or ended in view.</summary>
    /// <param name="next">The next set in the page's own words; empty when none is left. Shown only on the caller's phone.</param>
    [HttpPost("rest")]
    public async Task<IActionResult> Rest(string? endpoint, int sessionId, int? seconds, string? next, CancellationToken ct)
    {
        var profile = await profiles.GetAsync(ct);
        if (seconds is > 0 && !string.IsNullOrEmpty(endpoint) && profile.RestAlerts)
        {
            rests.Schedule(currentUser.UserId!, endpoint, sessionId, seconds.Value, next, profile.Language);
        }
        else
        {
            rests.Cancel(currentUser.UserId!);
        }

        return NoContent();
    }
}
