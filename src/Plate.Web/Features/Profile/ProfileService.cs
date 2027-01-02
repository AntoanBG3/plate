using Plate.Core.Domain;
using Plate.Core.Time;
using Plate.Web.Data;
using Plate.Web.Features;
using Plate.Web.Features.Diagnostics;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Features.Profile;

public class ProfileService(AppDbContext db, TimeProvider time, IHttpContextAccessor? http = null)
{
    // Read once per request: the layout, the targets and the page all need it.
    private UserProfile? profile;

    /// <summary>The current user's profile. Every user gets one when created, so this never returns null for a signed-in user.</summary>
    public async Task<UserProfile> GetAsync(CancellationToken ct) =>
        await FindAsync(ct) ?? throw new InvalidOperationException("The signed-in user has no profile.");

    /// <summary>The current user's profile, or null when there is none (a session can outlive a deleted account).</summary>
    public async Task<UserProfile?> FindAsync(CancellationToken ct) =>
        profile ??= await db.Profiles.SingleOrDefaultAsync(ct)
            ?? (StartupWarmUp.IsWarmUpUser(http?.HttpContext) ? StartupWarmUp.Profile(time.GetUtcNow()) : null);

    /// <summary>Saves the profile after checking it, including the SPEC 5.6 limits on cut and bulk rates.</summary>
    public async Task UpdateAsync(Action<UserProfile> change, CancellationToken ct)
    {
        if (StartupWarmUp.IsWarmUpUser(http?.HttpContext))
        {
            throw new InvalidOperationException("Profile writes are disabled during startup warm-up.");
        }
        var profile = await GetAsync(ct);
        var values = db.Entry(profile).CurrentValues;
        var before = values.Clone();
        try
        {
            change(profile);
            if (ProfileRules.Validate(profile, time.GetUtcNow().Year) is { } error)
                throw new ValidationException(error);
        }
        catch (ValidationException)
        {
            values.SetValues(before);
            throw;
        }

        await SaveWithFeaturesAsync(db, profile, ct);
    }

    // The older settings forms and automatic workout opt-in also share the same column.
    // Keep their bit update in the transaction with the rest of the caller's changes.
    internal static async Task SaveWithFeaturesAsync(AppDbContext db, UserProfile? profile, CancellationToken ct)
    {
        var flags = profile == null ? null : db.Entry(profile).Property(p => p.HiddenFeatures);
        if (flags == null || flags.OriginalValue == flags.CurrentValue)
        {
            await db.SaveChangesAsync(ct);
            return;
        }

        var changed = flags.OriginalValue ^ flags.CurrentValue;
        var hidden = flags.CurrentValue & changed;
        await using var tx = db.Database.CurrentTransaction == null ? await db.Database.BeginTransactionAsync(ct) : null;
        await db.Profiles.ExecuteUpdateAsync(u => u.SetProperty(p => p.HiddenFeatures,
            p => (p.HiddenFeatures & ~changed) | hidden), ct);
        flags.OriginalValue = flags.CurrentValue;
        flags.IsModified = false;
        await db.SaveChangesAsync(ct);
        if (tx != null) await tx.CommitAsync(ct);
    }

    // Two switches can save at once. Only change the bit this request controls.
    public async Task SetFeatureAsync(HiddenFeatures key, bool enabled, CancellationToken ct)
    {
        if (StartupWarmUp.IsWarmUpUser(http?.HttpContext)) throw new InvalidOperationException("Profile writes are disabled during startup warm-up.");
        await db.Profiles.ExecuteUpdateAsync(u => u.SetProperty(p => p.HiddenFeatures,
            p => enabled ? p.HiddenFeatures & ~key : p.HiddenFeatures | key), ct);
        if (profile != null)
        {
            var flags = db.Entry(profile).Property(p => p.HiddenFeatures);
            flags.CurrentValue = flags.OriginalValue = profile.HiddenFeatures.With(key, enabled);
            flags.IsModified = false;
        }
    }

    public async Task<DateOnly> TodayAsync(CancellationToken ct)
    {
        var profile = await GetAsync(ct);
        return UserClock.Today(time.GetUtcNow(), profile.TimeZoneId);
    }
}

/// <summary>Small read-only profile lookups used by other services.</summary>
public class ProfileLookup(AppDbContext db)
{
    public async Task<(decimal WeightIncrementKg, int WorkingSets, int RestSeconds)> TrainingDefaultsAsync(CancellationToken ct)
    {
        var defaults = await db.Profiles
            .Select(p => new { p.DefaultWeightIncrementKg, p.DefaultWorkingSets, p.DefaultRestSeconds })
            .SingleOrDefaultAsync(ct);
        return defaults is null
            ? (2.5m, TemplateExercise.DefaultWorkingSets, TemplateExercise.DefaultRestSeconds)
            : (defaults.DefaultWeightIncrementKg, defaults.DefaultWorkingSets, defaults.DefaultRestSeconds);
    }
}
