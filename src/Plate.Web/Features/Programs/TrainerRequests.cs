using Plate.Core.Domain;
using Plate.Core.Text;
using Plate.Web.Data;
using Plate.Web.Features.Admin;
using Plate.Web.Features.Feedback;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Features.Programs;

/// <summary>A request that waits for the administrator, with who asks.</summary>
public record WaitingTrainerRequest(string UserId, string Name, string Email, string? Message, DateTimeOffset CreatedAt);

/// <summary>Asking for the trainer role and the administrator's answer (SPEC 14.13).</summary>
public class TrainerRequests(AppDbContext db, UserManager<AppUser> users, RoleAdmin roles, AdminAuditLog audit, IFeedbackNotifier notifier, TimeProvider time)
{
    /// <summary>The signed-in user's last request, or null.</summary>
    public Task<TrainerRequest?> OwnAsync(CancellationToken ct) => db.TrainerRequests.AsNoTracking().SingleOrDefaultAsync(ct);

    /// <summary>Asks for the role. Does nothing while an earlier request still waits; after an answer it asks again.</summary>
    /// <param name="userId">The account, given because someone who has just joined isn't signed in yet.</param>
    public async Task AskAsync(string userId, string? message, CancellationToken ct)
    {
        var text = message?.Trim();
        if (text?.Length > TrainerRequest.MaxMessageLength)
        {
            throw new ValidationException(new LocalText("This can be at most {0} characters.", TrainerRequest.MaxMessageLength));
        }

        var user = await users.FindByIdAsync(userId) ?? throw new NotFoundException();
        if (await users.IsInRoleAsync(user, AppRoles.Trainer))
        {
            throw new ValidationException("You are already a trainer.");
        }

        text = string.IsNullOrEmpty(text) ? null : text;
        var now = time.GetUtcNow();
        // One statement, so two taps make one request and one message to the administrator.
        var asked = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "TrainerRequests" ("UserId", "Message", "Status", "CreatedAt")
            VALUES ({userId}, {text}, {nameof(TrainerRequestStatus.Pending)}, {now})
            ON CONFLICT ("UserId") DO UPDATE SET "Message" = excluded."Message", "Status" = excluded."Status", "CreatedAt" = excluded."CreatedAt", "DecidedAt" = NULL
            WHERE "TrainerRequests"."Status" <> {nameof(TrainerRequestStatus.Pending)}
            """, ct);
        if (asked > 0)
        {
            notifier.EnqueueText($"{Brand.Name}: {user.Email} asked to be a trainer.");
        }
    }

    /// <summary>Takes back the signed-in user's request while it waits.</summary>
    public Task WithdrawAsync(CancellationToken ct) =>
        db.TrainerRequests.Where(r => r.Status == TrainerRequestStatus.Pending).ExecuteDeleteAsync(ct);

    /// <summary>For the administrator: the requests that wait for an answer, the oldest first.</summary>
    public Task<List<WaitingTrainerRequest>> WaitingAsync(CancellationToken ct) =>
        db.TrainerRequests.IgnoreQueryFilters()
            .Where(r => r.Status == TrainerRequestStatus.Pending)
            .OrderBy(r => r.CreatedAt)
            .Select(r => new WaitingTrainerRequest(r.UserId,
                db.Profiles.IgnoreQueryFilters().Where(p => p.UserId == r.UserId).Select(p => p.DisplayName).First(),
                db.Users.Where(u => u.Id == r.UserId).Select(u => u.Email!).First(), r.Message, r.CreatedAt))
            .ToListAsync(ct);

    /// <summary>
    /// For the administrator: approves the request, which gives the role, or declines it. Returns the account's email. A
    /// request that was answered or taken back meanwhile is not found.
    /// </summary>
    public async Task<string> AnswerAsync(string userId, bool approved, CancellationToken ct)
    {
        var user = await users.FindByIdAsync(userId) ?? throw new NotFoundException();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (await CloseAsync(db, userId, approved ? TrainerRequestStatus.Approved : TrainerRequestStatus.Declined, time.GetUtcNow(), ct) == 0)
        {
            throw new NotFoundException();
        }

        if (approved)
        {
            await roles.SetAsync(user, AppRoles.Trainer, granted: true, ct); // audited there
        }
        else
        {
            await audit.WriteAsync(AuditActions.TrainerDecline, user.Email, null, ct);
        }

        await transaction.CommitAsync(ct);
        return user.Email ?? "?";
    }

    /// <summary>Records the answer to a request that still waits, and returns how many there were.</summary>
    internal static Task<int> CloseAsync(AppDbContext db, string userId, TrainerRequestStatus answer, DateTimeOffset at, CancellationToken ct) =>
        db.TrainerRequests.IgnoreQueryFilters()
            .Where(r => r.UserId == userId && r.Status == TrainerRequestStatus.Pending)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, answer).SetProperty(r => r.DecidedAt, at), ct);
}
