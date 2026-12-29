using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using FluentAssertions;
using Plate.Web.Data;
using Plate.Web.Features.Admin;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Plate.Web.Tests;

/// <summary>Signing in and out, passkeys and password changes are logged with the account's id, never its email (SPEC 9).</summary>
public class SignInLogTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    /// <summary>The browser's side of a passkey can't run in a test: this accepts the one passkey it knows, or throws.</summary>
    private sealed class FakePasskeys(UserManager<AppUser> users, FakePasskeys.Plan plan) : IPasskeyHandler<AppUser>
    {
        public sealed class Plan
        {
            public string? UserId { get; set; }
            public Exception? Throws { get; set; }
            public UserPasskeyInfo Passkey { get; } = new(RandomNumberGenerator.GetBytes(16), RandomNumberGenerator.GetBytes(77), DateTimeOffset.UtcNow, 0, ["internal"],
                true, true, true, RandomNumberGenerator.GetBytes(32), RandomNumberGenerator.GetBytes(32));
        }

        public Task<PasskeyCreationOptionsResult> MakeCreationOptionsAsync(PasskeyUserEntity userEntity, HttpContext httpContext) =>
            Task.FromResult(new PasskeyCreationOptionsResult { CreationOptionsJson = "{}", AttestationState = userEntity.Id });

        public Task<PasskeyRequestOptionsResult> MakeRequestOptionsAsync(AppUser? user, HttpContext httpContext) =>
            Task.FromResult(new PasskeyRequestOptionsResult { RequestOptionsJson = "{}", AssertionState = "state" });

        public Task<PasskeyAttestationResult> PerformAttestationAsync(PasskeyAttestationContext context) =>
            Task.FromResult(PasskeyAttestationResult.Success(plan.Passkey, new PasskeyUserEntity { Id = context.AttestationState!, Name = "x", DisplayName = "x" }));

        public async Task<PasskeyAssertionResult<AppUser>> PerformAssertionAsync(PasskeyAssertionContext context) =>
            plan.Throws is { } e ? throw e : PasskeyAssertionResult.Success(plan.Passkey, (await users.FindByIdAsync(plan.UserId!))!);
    }

    private AppFactory App(LogCapture logs, FakePasskeys.Plan? passkeys = null) =>
        new(fixture, services: s =>
        {
            s.AddSingleton<ILoggerProvider>(logs);
            if (passkeys is not null)
            {
                s.AddSingleton(passkeys);
                s.AddScoped<IPasskeyHandler<AppUser>, FakePasskeys>();
            }
        });

    private async Task<string> UserIdAsync(string email)
    {
        await using var db = fixture.CreateContext(null);
        return await db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync();
    }

    private static void ShouldLog(LogCapture logs, string text)
    {
        logs.Lines.Where(l => l.Text == text).Should().ContainSingle(text).Which.Level.Should().Be(LogLevel.Information);
    }

    private static Task<HttpResponseMessage> PasskeySignInAsync(HttpClient client, string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/account/passkey/login") { Content = JsonContent.Create(new { credential = "{}" }) };
        request.Headers.Add("RequestVerificationToken", token);
        return client.SendAsync(request);
    }

    [Fact]
    public async Task Signing_in_changing_the_password_and_signing_out_are_logged_with_the_user_id()
    {
        var logs = new LogCapture();
        await using var app = App(logs);
        var (email, password) = await app.CreateUserAsync();
        var id = await UserIdAsync(email);
        var client = app.NewClient();

        await AppFactory.LoginAsync(client, email, "wrong secret password");
        logs.Lines.Should().NotContain(l => l.Text.StartsWith("Signed in"), "a failed sign-in isn't one");
        await AppFactory.LoginAsync(client, email, password);
        ShouldLog(logs, $"Signed in with a password: user {id}");

        var token = await AppFactory.TokenAsync(client, "/settings");
        await AppFactory.PostAsync(client, "/settings/password", token, new()
        {
            ["currentPassword"] = password, ["newPassword"] = "another secret password", ["confirmPassword"] = "another secret password",
        });
        ShouldLog(logs, $"Password changed: user {id}");

        token = await AppFactory.TokenAsync(client, "/settings");
        await AppFactory.PostAsync(client, "/settings/logout-everywhere", token);
        ShouldLog(logs, $"Signed out everywhere: user {id}");

        await AppFactory.LoginAsync(client, email, "another secret password");
        token = await AppFactory.TokenAsync(client, "/settings");
        await AppFactory.PostAsync(client, "/account/logout", token);
        ShouldLog(logs, $"Signed out: user {id}");

        logs.Lines.Should().NotContain(l => l.Text.Contains("secret password") || l.Text.Contains(password));
        logs.Lines.Where(l => l.Text.Contains(id)).Should().NotContain(l => l.Text.Contains(email));
    }

    [Fact]
    public async Task Joining_and_resetting_a_password_with_a_link_are_logged_without_the_link_or_the_email()
    {
        var logs = new LogCapture();
        await using var app = App(logs);
        var email = $"{Guid.NewGuid():N}@test.local";
        async Task<string> TokenAsync(Func<IServiceProvider, Task<string>> create)
        {
            using var scope = app.Services.CreateScope();
            return await create(scope.ServiceProvider);
        }

        async Task SendAsync(string path, Dictionary<string, string> fields)
        {
            var client = app.NewClient();
            fields["__RequestVerificationToken"] = await AppFactory.TokenAsync(client, path);
            (await client.PostAsync(path, new FormUrlEncodedContent(fields))).StatusCode.Should().Be(HttpStatusCode.Redirect, path);
        }

        var invite = await TokenAsync(async s => (await s.GetRequiredService<InviteAdmin>().CreateAsync(null, "secret note", 7, default)).Token);
        await SendAsync($"/join/{invite}", new() { ["name"] = "Ivan", ["email"] = email, ["password"] = "a secret password" });
        var id = await UserIdAsync(email);
        ShouldLog(logs, $"Joined and signed in with an invite: user {id}");

        var reset = await TokenAsync(async s => (await s.GetRequiredService<PasswordResetAdmin>().CreateAsync(null, id, default)).Token);
        await SendAsync($"/reset/{reset}", new() { ["password"] = "another secret password" });
        ShouldLog(logs, $"Password changed and signed in with a reset link: user {id}");

        logs.Lines.Should().NotContain(l => l.Text.Contains(invite) || l.Text.Contains(reset) || l.Text.Contains(email) || l.Text.Contains("secret"));
    }

    [Fact]
    public async Task Adding_signing_in_with_and_removing_a_passkey_are_logged_with_the_user_id()
    {
        var logs = new LogCapture();
        var plan = new FakePasskeys.Plan();
        await using var app = App(logs, plan);
        var (email, password) = await app.CreateUserAsync();
        var client = app.NewClient();
        await AppFactory.LoginAsync(client, email, password);
        var id = plan.UserId = await UserIdAsync(email);
        var token = await AppFactory.TokenAsync(client, "/settings");

        var options = new HttpRequestMessage(HttpMethod.Post, "/account/passkey/creation-options") { Content = JsonContent.Create(new { password }) };
        options.Headers.Add("RequestVerificationToken", token);
        (await client.SendAsync(options)).StatusCode.Should().Be(HttpStatusCode.OK);
        var register = new HttpRequestMessage(HttpMethod.Post, "/account/passkey/register") { Content = JsonContent.Create(new { credential = "{}" }) };
        register.Headers.Add("RequestVerificationToken", token);
        (await client.SendAsync(register)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        ShouldLog(logs, $"Passkey added: user {id}");

        var other = app.NewClient();
        var otherToken = await AppFactory.TokenAsync(other, "/account/login");
        await AppFactory.PostAsync(other, "/account/passkey/request-options", otherToken);
        (await PasskeySignInAsync(other, otherToken)).StatusCode.Should().Be(HttpStatusCode.OK);
        ShouldLog(logs, $"Signed in with a passkey: user {id}");

        var key = WebEncoders.Base64UrlEncode(plan.Passkey.CredentialId);
        await AppFactory.PostAsync(client, $"/settings/passkeys/{key}/remove", token);
        ShouldLog(logs, $"Passkey removed: user {id}");
        logs.Lines.Where(l => l.Text.Contains("asskey")).Should().NotContain(l => l.Text.Contains(email) || l.Text.Contains(key));
    }

    [Fact]
    public async Task A_passkey_sign_in_that_throws_keeps_the_exceptions_type_without_its_message()
    {
        var logs = new LogCapture();
        await using var app = App(logs, new FakePasskeys.Plan { Throws = new PasskeyException("secret credential") });
        var client = app.NewClient();
        var token = await AppFactory.TokenAsync(client, "/account/login");
        await AppFactory.PostAsync(client, "/account/passkey/request-options", token);

        (await PasskeySignInAsync(client, token)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        logs.Starting("Passkey sign-in threw").Should().ContainSingle().Which.Should().Match<LogLine>(l =>
            l.Text == "Passkey sign-in threw PasskeyException" && l.Level == LogLevel.Warning && l.Exception == null);
        logs.Lines.Should().NotContain(l => l.Text.Contains("secret credential"));
    }
}
