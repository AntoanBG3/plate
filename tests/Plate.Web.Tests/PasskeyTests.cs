using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using FluentAssertions;
using Plate.Web.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;

namespace Plate.Web.Tests;

public class PasskeyTests(PostgresFixture db) : IDisposable, IClassFixture<PostgresFixture>
{
    private readonly AppFactory app = new(db);

    public void Dispose() => app.Dispose();

    /// <summary>Stores a made-up passkey on the account directly; the tests can't run a real WebAuthn ceremony.</summary>
    private async Task<byte[]> AddPasskeyAsync(string email)
    {
        var credentialId = RandomNumberGenerator.GetBytes(16);
        using var scope = app.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var passkey = new UserPasskeyInfo(credentialId, RandomNumberGenerator.GetBytes(77), DateTimeOffset.UtcNow, 0, ["internal"],
            true, true, true, RandomNumberGenerator.GetBytes(32), RandomNumberGenerator.GetBytes(32));
        (await users.AddOrUpdatePasskeyAsync((await users.FindByNameAsync(email))!, passkey)).Succeeded.Should().BeTrue();
        return credentialId;
    }

    /// <summary>JSON as passkey.js sends it, so that a refusal comes back as text rather than as a page.</summary>
    private static Task<HttpResponseMessage> AskAsync(HttpClient client, string path, string token, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("RequestVerificationToken", token);
        request.Headers.Add("HX-Request", "true");
        return client.SendAsync(request);
    }

    private async Task<IList<UserPasskeyInfo>> PasskeysAsync(string email)
    {
        using var scope = app.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        return await users.GetPasskeysAsync((await users.FindByNameAsync(email))!);
    }

    [Fact]
    public async Task Creation_options_need_a_signed_in_user()
    {
        var client = app.NewClient();
        var token = await AppFactory.TokenAsync(client, "/account/login");

        var response = await AskAsync(client, "/account/passkey/creation-options", token, new { password = "x" });

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Creation_options_carry_a_challenge_for_the_signed_in_user_after_the_password()
    {
        var (email, password) = await app.CreateUserAsync();
        var client = app.NewClient();
        await AppFactory.LoginAsync(client, email, password);
        var token = await AppFactory.TokenAsync(client, "/settings");

        var response = await AskAsync(client, "/account/passkey/creation-options", token, new { password });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = await response.Content.ReadAsStringAsync();
        json.Should().Contain("\"challenge\"").And.Contain(email);
    }

    [Fact]
    public async Task A_passkey_is_not_added_without_the_password()
    {
        var (client, email) = await app.SignedInClientAsync();
        var token = await AppFactory.TokenAsync(client, "/settings");
        foreach (var body in new object[] { new { password = "not the password" }, new { password = "" }, new { } })
        {
            var refused = await AskAsync(client, "/account/passkey/creation-options", token, body);
            refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await refused.Content.ReadAsStringAsync()).Should().Be("The current password is wrong.");
            refused.Headers.Contains("Set-Cookie").Should().BeFalse("nothing to register a passkey with is handed out");
        }

        // Going past the question doesn't help: there is no attestation state.
        (await AskAsync(client, "/account/passkey/register", token, new { credential = "{}" })).IsSuccessStatusCode.Should().BeFalse();
        (await PasskeysAsync(email)).Should().BeEmpty();
    }

    [Fact]
    public async Task Request_options_name_no_account()
    {
        // Usernameless sign-in: the options must not reveal which accounts exist, even to someone who names one.
        var (email, _) = await app.CreateUserAsync();
        var credentialId = await AddPasskeyAsync(email);
        var client = app.NewClient();
        var token = await AppFactory.TokenAsync(client, "/account/login");

        var response = await AppFactory.PostAsync(client, "/account/passkey/request-options", token, new() { ["email"] = email, ["username"] = email });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Contain("\"challenge\"")
            .And.NotContain(WebEncoders.Base64UrlEncode(credentialId)).And.NotContain("allowCredentials\":[{");
    }

    [Fact]
    public async Task A_garbage_assertion_does_not_sign_in()
    {
        var client = app.NewClient();
        var token = await AppFactory.TokenAsync(client, "/account/login");
        await AppFactory.PostAsync(client, "/account/passkey/request-options", token);
        var request = new HttpRequestMessage(HttpMethod.Post, "/account/passkey/login")
        {
            Content = JsonContent.Create(new { credential = "{\"id\":\"AAAA\",\"rawId\":\"AAAA\",\"type\":\"public-key\",\"response\":{}}" }),
        };
        request.Headers.Add("RequestVerificationToken", token);

        (await client.SendAsync(request)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        AppFactory.IsRedirectTo(await client.GetAsync("/today"), "https://localhost/account/login").Should().BeTrue();
    }

    [Fact]
    public async Task One_user_cannot_remove_another_users_passkey()
    {
        var (aEmail, _) = await app.CreateUserAsync();
        var credentialId = await AddPasskeyAsync(aEmail);

        var (b, _) = await app.SignedInClientAsync();
        var token = await AppFactory.TokenAsync(b, "/settings");
        var response = await AppFactory.PostAsync(b, $"/settings/passkeys/{WebEncoders.Base64UrlEncode(credentialId)}/remove", token);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await PasskeysAsync(aEmail)).Should().ContainSingle(p => p.CredentialId.SequenceEqual(credentialId));
    }

    [Fact]
    public async Task Users_can_remove_their_own_passkey()
    {
        var (client, email) = await app.SignedInClientAsync();
        var credentialId = await AddPasskeyAsync(email);

        (await client.GetStringAsync("/settings/security")).Should().Contain(WebEncoders.Base64UrlEncode(credentialId));
        var token = await AppFactory.TokenAsync(client, "/settings");
        var response = await AppFactory.PostAsync(client, $"/settings/passkeys/{WebEncoders.Base64UrlEncode(credentialId)}/remove", token);

        AppFactory.IsRedirectTo(response, "/settings/security").Should().BeTrue();
        (await PasskeysAsync(email)).Should().BeEmpty();
    }
}
