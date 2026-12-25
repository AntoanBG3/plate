using System.Net;
using System.Text.Json.Nodes;
using FluentAssertions;
using Plate.Core.Domain;
using Plate.Web.Cli;
using Plate.Web.Data;
using Plate.Web.Features;
using Plate.Web.Features.Admin;
using Plate.Web.Features.Feedback;
using Plate.Web.Features.Undo;
using Plate.Web.Features.Users;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Plate.Web.Tests;

/// <summary>One-time password reset links (SPEC 9 and 12).</summary>
public class PasswordResetTests(PostgresFixture fixture) : IDisposable, IClassFixture<PostgresFixture>
{
    private const string NewPassword = "a brand new passphrase";
    private readonly AppFactory app = new(fixture);

    public void Dispose() => app.Dispose();

    private async Task<(string UserId, string Email, string Password)> CreateUserAsync()
    {
        var (email, password) = await app.CreateUserAsync();
        await using var db = fixture.CreateContext(null);
        var id = await db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync();
        return (id, email, password);
    }

    private async Task<(PasswordReset Reset, string Token)> CreateLinkAsync(string userId)
    {
        using var scope = app.Services.CreateScope();
        var (reset, token, _) = await scope.ServiceProvider.GetRequiredService<PasswordResetAdmin>().CreateAsync(null, userId, default);
        return (reset, token);
    }

    private async Task<PasswordResetRedemption> RedeemAsync(string token, string password = NewPassword)
    {
        using var scope = app.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<PasswordResetService>().RedeemAsync(token, password, default);
    }

    private async Task<OpenPasswordReset?> FindOpenAsync(string token)
    {
        using var scope = app.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<PasswordResetService>().FindOpenAsync(token, default);
    }

    private async Task<PasswordReset> StoredAsync(string token)
    {
        await using var db = fixture.CreateContext(null);
        var hash = PasswordResetRules.Hash(token);
        return await db.PasswordResets.AsNoTracking().SingleAsync(r => r.TokenHash == hash);
    }

    [Fact]
    public async Task A_reset_over_SSH_closes_the_accounts_open_link()
    {
        var (userId, email, _) = await CreateUserAsync();
        var (_, token) = await CreateLinkAsync(userId);

        (await ResetPasswordCommand.RunAsync(app.Services, ["reset-password", "--email", email], new StringWriter(), new StringReader(NewPassword + "\n"))).Should().Be(0);

        (await FindOpenAsync(token)).Should().BeNull();
    }

    [Fact]
    public async Task Two_reset_links_cannot_share_a_token_hash()
    {
        var (userId, _, _) = await CreateUserAsync();
        var (_, hash) = PasswordResetRules.NewToken();
        await using var db = fixture.CreateContext(null);
        db.PasswordResets.Add(new PasswordReset { TokenHash = hash, UserId = userId, CreatedAt = DateTimeOffset.UtcNow, ExpiresAt = DateTimeOffset.UtcNow.AddHours(24) });
        await db.SaveChangesAsync();

        db.PasswordResets.Add(new PasswordReset { TokenHash = hash, UserId = userId, CreatedAt = DateTimeOffset.UtcNow, ExpiresAt = DateTimeOffset.UtcNow.AddHours(24) });
        await db.Invoking(d => d.SaveChangesAsync()).Should().ThrowAsync<DbUpdateException>();
    }

    [Fact]
    public async Task Deleting_the_account_cascades_its_reset_links()
    {
        var (userId, _, _) = await CreateUserAsync();
        var (reset, _) = await CreateLinkAsync(userId);

        await using var db = fixture.CreateContext(null);
        await db.Users.Where(u => u.Id == userId).ExecuteDeleteAsync();

        (await db.PasswordResets.AnyAsync(r => r.Id == reset.Id)).Should().BeFalse();
    }

    [Fact]
    public async Task Creating_stores_only_the_hash_sets_24h_expiry_revokes_previous_open_links_and_audits()
    {
        var (userId, email, _) = await CreateUserAsync();
        var before = DateTimeOffset.UtcNow;

        var (first, firstToken) = await CreateLinkAsync(userId);
        first.ExpiresAt.Should().BeCloseTo(before.AddHours(PasswordResetRules.ExpiryHours), TimeSpan.FromMinutes(1));
        (await FindOpenAsync(firstToken))!.Email.Should().Be(email);

        var (second, secondToken) = await CreateLinkAsync(userId);
        (await StoredAsync(firstToken)).RevokedAt.Should().NotBeNull("a newer link revokes the previous open one");
        (await FindOpenAsync(firstToken)).Should().BeNull();
        (await FindOpenAsync(secondToken))!.Email.Should().Be(email);

        await using var db = fixture.CreateContext(null);
        (await db.AdminAudit.AnyAsync(a => a.Action == AuditActions.PasswordResetLinkCreate && a.Target == email && a.Detail == second.Id.ToString())).Should().BeTrue();
    }

    [Fact]
    public async Task Dev_accounts_and_unknown_users_cannot_get_a_reset_link()
    {
        var (devId, devEmail, _) = await CreateUserAsync();
        (await RoleCommand.RunAsync(app.Services, ["role", "grant", "dev", "--email", devEmail], new StringWriter())).Should().Be(0);

        using var scope = app.Services.CreateScope();
        var admin = scope.ServiceProvider.GetRequiredService<PasswordResetAdmin>();
        await admin.Invoking(a => a.CreateAsync(null, devId, default)).Should().ThrowAsync<ValidationException>().WithMessage("*SSH*");
        await admin.Invoking(a => a.CreateAsync(null, "no-such-user", default)).Should().ThrowAsync<NotFoundException>();
    }

    [Fact]
    public async Task Only_an_open_reset_link_can_be_revoked_and_a_revoked_one_cannot_reset()
    {
        var (userId, email, oldPassword) = await CreateUserAsync();
        var (reset, token) = await CreateLinkAsync(userId);

        using var scope = app.Services.CreateScope();
        var admin = scope.ServiceProvider.GetRequiredService<PasswordResetAdmin>();
        await admin.RevokeAsync(reset.Id, default);
        await admin.Invoking(a => a.RevokeAsync(reset.Id, default)).Should().ThrowAsync<ValidationException>();
        await admin.Invoking(a => a.RevokeAsync(int.MaxValue, default)).Should().ThrowAsync<NotFoundException>();

        (await RedeemAsync(token)).Should().Be(PasswordResetRedemption.Invalid);
        AppFactory.IsRedirectTo(await AppFactory.LoginAsync(app.NewClient(), email, oldPassword), "/").Should().BeTrue();

        await using var db = fixture.CreateContext(null);
        (await db.AdminAudit.AnyAsync(a => a.Action == AuditActions.PasswordResetLinkRevoke && a.Target == email && a.Detail == reset.Id.ToString())).Should().BeTrue();
    }

    [Fact]
    public async Task Redeeming_sets_the_new_password_clears_lockout_rotates_stamp_keeps_passkeys_and_audits()
    {
        var (userId, email, oldPassword) = await CreateUserAsync();
        await SoftPasskey.RegisterAsync(app.Services, email);

        string stampBefore;
        using (var scope = app.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            var user = (await users.FindByIdAsync(userId))!;
            await users.SetLockoutEndDateAsync(user, DateTimeOffset.UtcNow.AddMinutes(15));
            stampBefore = user.SecurityStamp!;
        }

        var (reset, token) = await CreateLinkAsync(userId);
        var result = await RedeemAsync(token);

        result.Status.Should().Be(PasswordResetRedemptionStatus.Redeemed);
        result.User!.Email.Should().Be(email);
        (await StoredAsync(token)).UsedAt.Should().NotBeNull();
        (await FindOpenAsync(token)).Should().BeNull();

        using (var scope = app.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            var user = (await users.FindByIdAsync(userId))!;
            user.SecurityStamp.Should().NotBe(stampBefore, "other sessions must sign out");
            (await users.IsLockedOutAsync(user)).Should().BeFalse();
        }

        await using (var db = fixture.CreateContext(null))
        {
            (await db.UserPasskeys.CountAsync(p => p.UserId == userId)).Should().Be(1, "existing passkeys stay");
            (await db.AdminAudit.AnyAsync(a => a.Action == AuditActions.PasswordResetLinkUse && a.Target == email && a.Detail == reset.Id.ToString())).Should().BeTrue();
        }

        AppFactory.IsRedirectTo(await AppFactory.LoginAsync(app.NewClient(), email, oldPassword), "/").Should().BeFalse();
        AppFactory.IsRedirectTo(await AppFactory.LoginAsync(app.NewClient(), email, NewPassword), "/").Should().BeTrue();
    }

    [Fact]
    public async Task A_used_expired_unknown_or_dev_promoted_token_resets_nothing()
    {
        var (userId, email, oldPassword) = await CreateUserAsync();
        var (_, used) = await CreateLinkAsync(userId);
        (await RedeemAsync(used, "first reset passphrase")).Status.Should().Be(PasswordResetRedemptionStatus.Redeemed);

        var (_, expired) = await CreateLinkAsync(userId);
        await using (var db = fixture.CreateContext(null))
        {
            var hash = PasswordResetRules.Hash(expired);
            await db.PasswordResets.Where(r => r.TokenHash == hash)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.ExpiresAt, DateTimeOffset.UtcNow.AddSeconds(-1)));
        }

        var (promotedId, promotedEmail, promotedPassword) = await CreateUserAsync();
        var (_, promotedToken) = await CreateLinkAsync(promotedId);
        (await RoleCommand.RunAsync(app.Services, ["role", "grant", "dev", "--email", promotedEmail], new StringWriter())).Should().Be(0);
        (await FindOpenAsync(promotedToken)).Should().BeNull();

        foreach (var token in new[] { used, expired, promotedToken, PasswordResetRules.NewToken().Token, "" })
        {
            (await RedeemAsync(token, "should never apply")).Should().Be(PasswordResetRedemption.Invalid);
        }

        AppFactory.IsRedirectTo(await AppFactory.LoginAsync(app.NewClient(), promotedEmail, promotedPassword), "/").Should().BeTrue();
        AppFactory.IsRedirectTo(await AppFactory.LoginAsync(app.NewClient(), email, oldPassword), "/").Should().BeFalse();
    }

    [Fact]
    public async Task Two_redemptions_of_one_token_at_once_succeed_only_once()
    {
        var (userId, _, _) = await CreateUserAsync();
        var (_, token) = await CreateLinkAsync(userId);

        var results = await Task.WhenAll(
            RedeemAsync(token, "first concurrent password"),
            RedeemAsync(token, "second concurrent password"));

        results.Select(r => r.Status).Should().BeEquivalentTo([PasswordResetRedemptionStatus.Redeemed, PasswordResetRedemptionStatus.Invalid]);
    }

    [Fact]
    public async Task A_short_password_leaves_the_link_open_and_keeps_the_old_password()
    {
        var (userId, email, oldPassword) = await CreateUserAsync();
        var (_, token) = await CreateLinkAsync(userId);

        var failed = await RedeemAsync(token, "11 characte");
        failed.Status.Should().Be(PasswordResetRedemptionStatus.Failed);
        failed.Errors.Should().Contain("The password needs at least 12 characters.");
        (await StoredAsync(token)).UsedAt.Should().BeNull();
        (await FindOpenAsync(token))!.Email.Should().Be(email);
        AppFactory.IsRedirectTo(await AppFactory.LoginAsync(app.NewClient(), email, oldPassword), "/").Should().BeTrue();

        (await RedeemAsync(token, NewPassword)).Status.Should().Be(PasswordResetRedemptionStatus.Redeemed);
    }

    [Fact]
    public async Task Creating_and_using_a_reset_link_each_send_a_Telegram_alert_without_the_token()
    {
        var telegram = new Telegram();
        using var alerting = new AppFactory(fixture,
            settings: new Dictionary<string, string?> { ["Telegram:BotToken"] = "123:secret", ["Telegram:ChatId"] = "42", ["Telegram:BaseUrl"] = "http://telegram.test/" },
            services: s => s.AddHttpClient(FeedbackNotifierWorker.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => telegram));
        _ = alerting.Server;

        var (email, _) = await alerting.CreateUserAsync();
        string userId;
        await using (var db = fixture.CreateContext(null))
        {
            userId = await db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync();
        }

        string token;
        using (var scope = alerting.Services.CreateScope())
        {
            (_, token, _) = await scope.ServiceProvider.GetRequiredService<PasswordResetAdmin>().CreateAsync(null, userId, default);
        }

        var createdMessage = await telegram.NextAsync();
        createdMessage.Should().Contain("password reset link created").And.Contain(email).And.NotContain(token);

        using (var scope = alerting.Services.CreateScope())
        {
            (await scope.ServiceProvider.GetRequiredService<PasswordResetService>().RedeemAsync(token, NewPassword, default))
                .Status.Should().Be(PasswordResetRedemptionStatus.Redeemed);
        }

        var usedMessage = await telegram.NextAsync();
        usedMessage.Should().Contain("reset their password").And.Contain(email).And.NotContain(token);
    }

    [Fact]
    public async Task Retention_purge_removes_reset_links_older_than_90_days()
    {
        var (userId, _, _) = await CreateUserAsync();
        var now = DateTimeOffset.UtcNow;
        var old = new PasswordReset { TokenHash = PasswordResetRules.NewToken().Hash, UserId = userId, CreatedAt = now.AddDays(-91), ExpiresAt = now.AddDays(-90) };
        var recent = new PasswordReset { TokenHash = PasswordResetRules.NewToken().Hash, UserId = userId, CreatedAt = now.AddDays(-10), ExpiresAt = now.AddDays(-9) };
        await using (var db = fixture.CreateContext(null))
        {
            db.AddRange(old, recent);
            await db.SaveChangesAsync();
            await SoftDeletePurge.PurgeFeedbackAsync(db, now, default);
            (await db.PasswordResets.AnyAsync(r => r.Id == old.Id)).Should().BeFalse();
            (await db.PasswordResets.AnyAsync(r => r.Id == recent.Id)).Should().BeTrue();
        }
    }

    private sealed class Telegram : HttpMessageHandler
    {
        private readonly System.Threading.Channels.Channel<string> texts = System.Threading.Channels.Channel.CreateUnbounded<string>();

        public async Task<string> NextAsync() => await texts.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!;
            await texts.Writer.WriteAsync(body["text"]!.GetValue<string>(), ct);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"ok\":true}") };
        }
    }
}
