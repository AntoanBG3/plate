using System.Security.Cryptography;
using Plate.Web.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Features.Push;

/// <summary>
/// The key pair that identifies the app to push services (VAPID). Made by the app the first time it is needed and stored
/// encrypted with Data Protection, so there is nothing to set up. Every browser is subscribed to this one key.
/// </summary>
public sealed class PushKeys(IServiceScopeFactory scopes, IDataProtectionProvider protection, TimeProvider time, ILogger<PushKeys> log) : IDisposable
{
    public const string SettingName = "Push:VapidKey";

    private readonly IDataProtector protector = protection.CreateProtector("Plate.Push.VapidKey");
    private readonly SemaphoreSlim gate = new(1, 1);
    private byte[]? key;

    public async Task<string> PublicKeyAsync(CancellationToken ct)
    {
        using var ecdsa = await GetAsync(ct);
        return WebPushMessage.PublicKey(ecdsa);
    }

    /// <summary>A copy of the key for the caller to use and dispose.</summary>
    public async Task<ECDsa> GetAsync(CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            key ??= await LoadAsync(ct);
        }
        finally
        {
            gate.Release();
        }

        var ecdsa = ECDsa.Create();
        ecdsa.ImportPkcs8PrivateKey(key, out _);
        return ecdsa;
    }

    private async Task<byte[]> LoadAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (await StoredAsync(db, ct) is { } stored)
        {
            try
            {
                return Convert.FromBase64String(protector.Unprotect(stored));
            }
            catch (CryptographicException)
            {
                // The Data Protection keys were lost. Subscriptions belong to the old key, so no message could reach them.
                log.LogWarning("The push key can't be read any more. Making a new one; notifications have to be turned on again.");
                await db.PushSubscriptions.IgnoreQueryFilters().ExecuteDeleteAsync(ct);
                await db.AppSettings.Where(s => s.Name == SettingName && s.Value == stored).ExecuteDeleteAsync(ct);
            }
        }

        using var made = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var bytes = made.ExportPkcs8PrivateKey();
        // Another instance may be starting at the same moment: whichever is stored first is the key.
        await db.Database.ExecuteSqlAsync(
            $"""INSERT INTO "AppSettings" ("Name", "Value", "UpdatedAt") VALUES ({SettingName}, {protector.Protect(Convert.ToBase64String(bytes))}, {time.GetUtcNow()}) ON CONFLICT DO NOTHING""", ct);
        return Convert.FromBase64String(protector.Unprotect((await StoredAsync(db, ct))!));
    }

    private static Task<string?> StoredAsync(AppDbContext db, CancellationToken ct) =>
        db.AppSettings.Where(s => s.Name == SettingName).Select(s => s.Value).SingleOrDefaultAsync(ct);

    public void Dispose() => gate.Dispose();
}
