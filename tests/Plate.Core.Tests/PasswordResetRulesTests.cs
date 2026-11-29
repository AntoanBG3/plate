using FluentAssertions;
using Plate.Core.Domain;

namespace Plate.Core.Tests;

public class PasswordResetRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

    private static PasswordReset Open() => new() { UserId = "u1", CreatedAt = Now.AddHours(-1), ExpiresAt = Now.AddHours(23) };

    [Fact]
    public void An_unused_reset_before_its_expiry_is_open() =>
        PasswordResetRules.Status(Open(), Now).Should().Be(PasswordResetStatus.Open);

    [Fact]
    public void A_reset_expires_at_its_expiry_time_not_after_it()
    {
        var reset = Open();
        reset.ExpiresAt = Now;
        PasswordResetRules.Status(reset, Now).Should().Be(PasswordResetStatus.Expired);
        PasswordResetRules.Status(reset, Now.AddTicks(-1)).Should().Be(PasswordResetStatus.Open);
    }

    [Fact]
    public void Used_wins_over_revoked_and_expired()
    {
        var reset = Open();
        reset.UsedAt = Now.AddHours(-1);
        reset.RevokedAt = Now;
        reset.ExpiresAt = Now.AddHours(-1);
        PasswordResetRules.Status(reset, Now).Should().Be(PasswordResetStatus.Used);
    }

    [Fact]
    public void Revoked_wins_over_expired()
    {
        var reset = Open();
        reset.RevokedAt = Now.AddHours(-2);
        reset.ExpiresAt = Now.AddHours(-1);
        PasswordResetRules.Status(reset, Now).Should().Be(PasswordResetStatus.Revoked);
    }

    [Fact]
    public void The_open_query_agrees_with_the_status()
    {
        var resets = new List<PasswordReset>
        {
            Open(),
            new() { UserId = "u1", ExpiresAt = Now },
            new() { UserId = "u1", ExpiresAt = Now.AddHours(1), UsedAt = Now },
            new() { UserId = "u1", ExpiresAt = Now.AddHours(1), RevokedAt = Now },
        };

        resets.AsQueryable().WhereOpen(Now).Should().Equal(resets.Where(r => PasswordResetRules.Status(r, Now) == PasswordResetStatus.Open));
    }

    [Fact]
    public void A_token_is_43_url_safe_characters_and_comes_with_its_hash()
    {
        var (token, hash) = PasswordResetRules.NewToken();
        token.Should().HaveLength(43).And.MatchRegex("^[A-Za-z0-9_-]+$");
        hash.Should().Equal(PasswordResetRules.Hash(token));
    }
}
