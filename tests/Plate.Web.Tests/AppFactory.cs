using System.Net;
using System.Text.RegularExpressions;
using Plate.Web.Data;
using Plate.Web.Features.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Plate.Web.Tests;

/// <summary>The real app on the test Postgres, in a non-Development environment like production.</summary>
public sealed class AppFactory(PostgresFixture db, int loginLimit = 1000, IDictionary<string, string?>? settings = null, Action<IServiceCollection>? services = null)
    : WebApplicationFactory<Program>
{
    // Every test class runs its own host, and each host watches its content and web roots for changes (the Razor
    // file version provider asks for it). On Linux each watch is an inotify instance, and the default limit is 128
    // per user: on GitHub's runners about 90 Web tests failed with "the configured user limit (128) on the number of
    // inotify instances has been reached". Polling makes no instances, and nothing in a test changes those files.
    static AppFactory() => Environment.SetEnvironmentVariable("DOTNET_USE_POLLING_FILE_WATCHER", "1");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        // Outside Development the host doesn't load the static web assets manifest, which maps the compressed copies
        // in obj/; without it every request with Accept-Encoding gets an empty 200 (browsers always send one).
        builder.UseStaticWebAssets();
        builder.UseSetting("ConnectionStrings:Default", db.ConnectionString);
        builder.UseSetting("RateLimits:LoginPerWindow", loginLimit.ToString());
        // Never reach the real OpenRouter from tests: nothing listens on the discard port.
        builder.UseSetting("OpenRouter:BaseUrl", "http://127.0.0.1:9/");
        // Skip post-start warm-up by default so every test host doesn't pay its cost; StartupWarmUpTests turns it on.
        builder.UseSetting("Startup:WarmUp", "false");
        // The fixture's databases are copies of one that is already migrated and seeded, and checking that again in every
        // app took over a third of the Web tests' time. An app that a test gives another database prepares it as usual.
        if (settings?.ContainsKey("ConnectionStrings:Default") != true)
        {
            builder.UseSetting("Startup:PrepareData", "false");
        }

        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureTestServices(s =>
        {
            // A signed-in test hashes its password twice, at about 60 ms each with the real number of rounds.
            s.Configure<PasswordHasherOptions>(o => o.IterationCount = 1);
            services?.Invoke(s);
        });
    }

    public static WebApplicationFactoryClientOptions HttpsClientOptions => new()
    {
        // https so the Secure auth cookie is sent back.
        BaseAddress = new Uri("https://localhost"),
        AllowAutoRedirect = false,
        HandleCookies = true,
    };

    public HttpClient NewClient() => CreateClient(HttpsClientOptions);

    /// <summary>A new user, signed in on a new client.</summary>
    public async Task<(HttpClient Client, string Email)> SignedInClientAsync()
    {
        var (email, password) = await CreateUserAsync();
        var client = NewClient();
        await LoginAsync(client, email, password);
        return (client, email);
    }

    /// <summary>The same with the account's id, for tests that put its data straight into the database.</summary>
    public async Task<(HttpClient Client, string UserId)> SignedInUserAsync()
    {
        var (client, email) = await SignedInClientAsync();
        await using var context = db.CreateContext(null);
        return (client, await context.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync());
    }

    /// <summary>The password of every account <see cref="CreateUserAsync"/> makes.</summary>
    public const string Password = "correct horse battery";

    /// <summary>A new account. Unless <paramref name="onboarded"/> is false it has done the setup chat, so pages load directly.</summary>
    public async Task<(string Email, string Password)> CreateUserAsync(bool onboarded = true)
    {
        var email = $"{Guid.NewGuid():N}@test.local";
        using var scope = Services.CreateScope();
        var errors = await scope.ServiceProvider.GetRequiredService<UserCreator>().CreateAsync(email, "Test", Password, default);
        if (errors.Count > 0)
        {
            throw new InvalidOperationException(string.Join(" ", errors));
        }

        if (onboarded)
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var id = await db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync();
            await db.Profiles.IgnoreQueryFilters().Where(p => p.UserId == id)
                .ExecuteUpdateAsync(p => p.SetProperty(x => x.OnboardedAt, DateTimeOffset.UtcNow));
        }

        return (email, Password);
    }

    public static async Task<string> TokenAsync(HttpClient client, string path) => Token(await client.GetStringAsync(path), path);

    public static string Token(string html, string path)
    {
        var match = Regex.Match(html, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"");
        if (!match.Success)
        {
            match = Regex.Match(html, "\"RequestVerificationToken\": \"([^\"]+)\"");
        }

        return match.Success ? match.Groups[1].Value : throw new InvalidOperationException($"No antiforgery token on {path}.");
    }

    public static async Task<string> QueueOwnerAsync(HttpClient client)
    {
        var html = await client.GetStringAsync("/settings");
        return Regex.Match(html, "data-user-id=\"([^\"]+)\"").Groups[1].Value;
    }

    public static async Task<HttpResponseMessage> LoginAsync(HttpClient client, string email, string password, string? returnUrl = null)
    {
        var token = await TokenAsync(client, "/account/login");
        var fields = new Dictionary<string, string>
        {
            ["email"] = email,
            ["password"] = password,
            ["__RequestVerificationToken"] = token,
        };
        if (returnUrl is not null)
        {
            fields["returnUrl"] = returnUrl;
        }

        return await client.PostAsync("/account/login", new FormUrlEncodedContent(fields));
    }

    public static Task<HttpResponseMessage> PostAsync(HttpClient client, string path, string token, Dictionary<string, string>? fields = null)
    {
        var payload = new Dictionary<string, string>(fields ?? []);
        payload.TryAdd("requestId", Guid.NewGuid().ToString());
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(payload) };
        request.Headers.Add("RequestVerificationToken", token);
        request.Headers.Add("HX-Request", "true");
        return client.SendAsync(request);
    }

    public static bool IsRedirectTo(HttpResponseMessage response, string pathPrefix) =>
        response.StatusCode == HttpStatusCode.Redirect && response.Headers.Location?.OriginalString.StartsWith(pathPrefix) == true;
}
