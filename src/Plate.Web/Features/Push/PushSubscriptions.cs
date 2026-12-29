using Plate.Core.Domain;
using Plate.Web.Data;
using Plate.Web.Features.Localization;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Features.Push;

/// <summary>The browsers the current user gets notifications on (SPEC 6.9).</summary>
public class PushSubscriptions(AppDbContext db, ICurrentUser currentUser, PushSender sender, Localizer localizer, TimeProvider time)
{
    private string UserId => currentUser.UserId ?? throw new InvalidOperationException("No signed-in user.");

    /// <summary>
    /// Adds this browser, or takes it over from the account that used it before on the same phone. Pages repeat this once
    /// per app start, and for a browser that is known already nothing is written.
    /// </summary>
    public async Task AddAsync(string endpoint, string p256dh, string auth, CancellationToken ct)
    {
        if (!PushSender.IsPushService(endpoint) || !WebPushMessage.AreKeysValid(p256dh, auth))
        {
            throw new ValidationException("This browser's notifications aren't supported.");
        }

        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO "PushSubscriptions" ("UserId", "Endpoint", "P256dh", "Auth", "CreatedAt")
            VALUES ({UserId}, {endpoint}, {p256dh}, {auth}, {time.GetUtcNow()})
            ON CONFLICT ("Endpoint") DO UPDATE SET "UserId" = EXCLUDED."UserId", "P256dh" = EXCLUDED."P256dh", "Auth" = EXCLUDED."Auth", "CreatedAt" = EXCLUDED."CreatedAt"
            WHERE "PushSubscriptions"."UserId" <> EXCLUDED."UserId" OR "PushSubscriptions"."P256dh" <> EXCLUDED."P256dh" OR "PushSubscriptions"."Auth" <> EXCLUDED."Auth"
            """, ct);
        var kept = db.PushSubscriptions.OrderByDescending(s => s.CreatedAt).ThenByDescending(s => s.Id).Take(PushSubscription.MaxPerUser).Select(s => s.Id);
        await db.PushSubscriptions.Where(s => !kept.Contains(s.Id)).ExecuteDeleteAsync(ct);
    }

    public Task<bool> AnyAsync(CancellationToken ct) => db.PushSubscriptions.AnyAsync(ct);

    public Task RemoveAsync(string endpoint, CancellationToken ct) =>
        db.PushSubscriptions.Where(s => s.Endpoint == endpoint).ExecuteDeleteAsync(ct);

    public Task RemoveAllAsync(CancellationToken ct) => db.PushSubscriptions.ExecuteDeleteAsync(ct);

    public async Task TestAsync(string endpoint, CancellationToken ct)
    {
        var to = await db.PushSubscriptions.AsNoTracking().SingleOrDefaultAsync(s => s.Endpoint == endpoint, ct)
            ?? throw new ValidationException("Turn notifications off and on again on this phone.");
        var L = localizer;
        var text = new PushNotification(L["Notifications work"], L["This is how Plate reaches you."], "/settings/notifications", "test");
        var result = await sender.SendAsync(to, text, TimeSpan.FromMinutes(5), ct);
        if (result != PushResult.Sent)
        {
            throw new ValidationException(result == PushResult.Gone
                ? "Turn notifications off and on again on this phone."
                : "The notification couldn't be sent. Try again in a moment.");
        }
    }
}
