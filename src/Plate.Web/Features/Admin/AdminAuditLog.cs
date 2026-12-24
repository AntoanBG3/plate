using System.Security.Claims;
using Plate.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Features.Admin;

/// <summary>
/// Writes and reads the admin audit trail (SPEC 12). In a web request it records the signed-in account and the client
/// address; without one (the CLI) it records Via = Cli.
/// </summary>
public class AdminAuditLog(AppDbContext db, IHttpContextAccessor http, TimeProvider time)
{
    public async Task WriteAsync(string action, string? target, string? detail, CancellationToken ct)
    {
        var context = http.HttpContext;
        db.AdminAudit.Add(new AdminAudit
        {
            At = time.GetUtcNow(),
            UserId = context?.User.FindFirstValue(ClaimTypes.NameIdentifier),
            Via = context is null ? AdminVia.Cli : AdminVia.Web,
            Action = action,
            Target = Shorten(target, AdminAudit.MaxTargetLength),
            Ip = context?.Connection.RemoteIpAddress?.ToString(),
            Detail = Shorten(detail, AdminAudit.MaxDetailLength),
        });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>A long value is cut to what its column holds: an email can be longer, and the action must still be recorded.</summary>
    private static string? Shorten(string? text, int length) => text?.Length > length ? text[..(length - 1)] + "…" : text;

    /// <summary>"the CLI" or "the web from 1.2.3.4", for alert texts.</summary>
    public string Origin => http.HttpContext is { } context ? $"the web from {context.Connection.RemoteIpAddress}" : "the CLI";

    public const int PageSize = 50;

    /// <summary>A page of all of it, newest first.</summary>
    public Task<Paged<AdminAudit>> PageAsync(int page, CancellationToken ct) =>
        db.AdminAudit.AsNoTracking().OrderByDescending(a => a.At).ThenByDescending(a => a.Id).PageAsync(page, PageSize, ct);

    public Task<List<AdminAudit>> RecentAsync(DateTimeOffset since, int limit, CancellationToken ct) =>
        db.AdminAudit.AsNoTracking().Where(a => a.At >= since).OrderByDescending(a => a.At).Take(limit).ToListAsync(ct);
}

/// <summary>The audit action names, kept short and stable for the CLI's output.</summary>
public static class AuditActions
{
    public const string Unlock = "unlock";
    public const string UnlockFailed = "unlock-failed";
    public const string Lock = "lock";
    public const string KeySet = "key-set";
    public const string KeyTest = "key-test";
    public const string KeyRemove = "key-remove";
    public const string ModelSet = "model-set";
    public const string EffortSet = "effort-set";
    public const string Status = "status";
    public const string ChangelogAdd = "changelog-add";
    public const string ChangelogRemove = "changelog-remove";
    public const string Eval = "eval";
    public const string ExportCases = "export-cases";
    public const string RoleGrant = "role-grant";
    public const string RoleRevoke = "role-revoke";
    public const string TrainerDecline = "trainer-decline";
    public const string InviteCreate = "invite-create";
    public const string InviteRevoke = "invite-revoke";
    public const string InviteRedeem = "invite-redeem";
    public const string PasswordReset = "password-reset";
    public const string PasswordResetLinkCreate = "reset-link-create";
    public const string PasswordResetLinkRevoke = "reset-link-revoke";
    public const string PasswordResetLinkUse = "reset-link-use";
    public const string UserUpdate = "user-update";
    public const string UserDelete = "user-delete";
    public const string ExerciseCreate = "exercise-create";
    public const string ExerciseUpdate = "exercise-update";
    public const string ExerciseArchive = "exercise-archive";
    public const string ExerciseRestore = "exercise-restore";
    public const string ExerciseDelete = "exercise-delete";
    public const string FoodCreate = "food-create";
    public const string FoodUpdate = "food-update";
    public const string FoodDelete = "food-delete";
    public const string LabelPhotoDownload = "label-photo-download";
    public const string BarcodeRefresh = "barcode-refresh";
    public const string CategoryFill = "category-fill";
    public const string WarmShortNames = "warm-names";
}
