using Plate.Core.Domain;
using Plate.Core.Reminders;
using Plate.Web.Data;
using Plate.Web.Features.Localization;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Features.Push;

/// <summary>Once a minute, reminds whoever asked for it and hasn't weighed in yet today (SPEC 5.15).</summary>
public sealed class WeighInReminders(IServiceScopeFactory scopes, TimeProvider time, Localizer localizer, ILogger<WeighInReminders> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await SendDueAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log.LogWarning(ex, "Weigh-in reminders failed.");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The app is stopping.
        }
    }

    /// <summary>Runs without a user, so it passes the query filters by; every query names the user it is for.</summary>
    /// <returns>How many people were reminded.</returns>
    public async Task<int> SendDueAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var sender = scope.ServiceProvider.GetRequiredService<PushSender>();
        var now = time.GetUtcNow();
        var asked = await db.Profiles.IgnoreQueryFilters().AsNoTracking()
            .Where(p => p.WeighInReminder && db.PushSubscriptions.IgnoreQueryFilters().Any(s => s.UserId == p.UserId))
            .Select(p => new { p.UserId, p.TimeZoneId, p.Language, p.WeighInReminderTime, p.WeighInReminderDays, p.WeighInRemindedOn })
            .ToListAsync(ct);
        var count = 0;
        foreach (var p in asked)
        {
            var local = TimeZoneInfo.ConvertTime(now, TimeZoneInfo.FindSystemTimeZoneById(p.TimeZoneId)).DateTime;
            var today = DateOnly.FromDateTime(local);
            if (!WeighInReminder.IsDue(p.WeighInReminderTime, p.WeighInReminderDays, p.WeighInRemindedOn, local)
                || await db.Bodyweights.IgnoreQueryFilters().AnyAsync(b => b.UserId == p.UserId && b.Date == today, ct))
            {
                continue;
            }

            // Marked before it is sent, so a crash in between can't remind twice.
            var profile = db.Profiles.IgnoreQueryFilters().Where(x => x.UserId == p.UserId);
            await profile.ExecuteUpdateAsync(s => s.SetProperty(x => x.WeighInRemindedOn, today), ct);
            var to = await db.PushSubscriptions.IgnoreQueryFilters().AsNoTracking().Where(s => s.UserId == p.UserId).ToListAsync(ct);
            var results = new List<PushResult>();
            foreach (var subscription in to)
            {
                results.Add(await sender.SendAsync(subscription, Text(p.Language), WeighInReminder.Late, ct));
            }

            if (results.Contains(PushResult.Sent))
            {
                count++;
            }
            else if (results.Contains(PushResult.Failed))
            {
                // Nothing got out, such as while the server is offline: the next minute tries again.
                await profile.ExecuteUpdateAsync(s => s.SetProperty(x => x.WeighInRemindedOn, p.WeighInRemindedOn), ct);
            }
        }

        return count;
    }

    private PushNotification Text(Language language) => localizer.In(language, L =>
        new PushNotification(L["Time to weigh in"], L["Before breakfast is best. Tap to write it down."], "/today", "weigh-in"));
}
