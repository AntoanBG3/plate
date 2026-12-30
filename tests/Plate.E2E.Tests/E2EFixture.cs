using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Plate.Web.Tests;
using Microsoft.Playwright;

namespace Plate.E2E.Tests;

/// <summary>
/// The real app on Kestrel at http://localhost (a secure context, so service workers and passkeys work without a trusted
/// certificate), on the test Postgres, with Playwright's Chromium and WebKit. WebKit is the closest engine to iOS Safari.
/// Each test class gets its own fixture, with its own database and apps, so classes run in parallel; the browsers are
/// shared by the whole run and every phone is a new browser context.
/// </summary>
public sealed class E2EFixture : IAsyncLifetime
{
    public const string Chromium = "chromium";

    /// <summary>Given to a test as an argument ([InlineData]), never used inside one: CI tells WebKit's tests from the
    /// others by their names (tools/check.sh).</summary>
    public const string WebKit = "webkit";

    private static readonly Lazy<Task<IPlaywright>> Playwright = new(StartPlaywrightAsync);
    private static readonly Dictionary<string, Task<IBrowser>> Browsers = [];

    private readonly PostgresFixture db = new();
    private AppFactory? factory;
    private AppFactory? aiFactory;
    private string? aiBaseUrl;
    private Dictionary<string, string?> settings = [];

    public string BaseUrl { get; private set; } = "";

    /// <summary>A second app on the same database whose AI models are stubs (AiStubs.cs), as if a key were set. Started lazily on first use.</summary>
    public string AiBaseUrl => EnsureAiBaseUrl();

    public AppFactory App => factory ?? throw new InvalidOperationException("Not started.");

    public PostgresFixture Db => db;

    public async Task InitializeAsync()
    {
        await db.InitializeAsync();

        // Every test signs in from the same address, so the login, passkey and join limits are raised for the run.
        settings = new Dictionary<string, string?>
        {
            ["Auth:HostCookies"] = "false",
            ["RateLimits:LoginGlobalPerWindow"] = "10000",
            ["RateLimits:PasskeyOptionsPerWindow"] = "10000",
            ["RateLimits:JoinPerWindow"] = "10000",
            ["RateLimits:ResetPerWindow"] = "10000",
        };
        // Reading a saved meal again would call OpenRouter, and only the admin area asks for it.
        factory = new AppFactory(db, settings: settings, services: s => s.AddScoped<Plate.Web.Features.Feedback.IParseEvaluator, StubParseEvaluator>());
        BaseUrl = StartOnLoopback(factory);
    }

    private string EnsureAiBaseUrl()
    {
        if (aiBaseUrl is null)
        {
            aiFactory = new AppFactory(db, settings: settings, services: s =>
            {
                s.AddScoped<Plate.Core.Nutrition.IFoodParser, StubFoodParser>();
                s.AddScoped<Plate.Core.Nutrition.IFoodNamer, StubFoodNamer>();
                s.AddScoped<Plate.Core.Nutrition.IFoodEstimator, StubFoodEstimator>();
                s.AddScoped<Plate.Core.Onboarding.IOnboardingAssistant, StubOnboardingAssistant>();
                s.AddScoped<Plate.Core.Summary.IWeeklySummaryWriter, StubWeeklySummaryWriter>();
                s.AddHttpContextAccessor();
                s.AddScoped<Plate.Core.Nutrition.ILabelReader, StubLabelReader>();
                s.AddScoped<Plate.Core.Nutrition.IMealPhotoReader, StubMealPhotoReader>();
                s.AddScoped<Plate.Core.Speech.ISpeechTranscriber, StubTranscriber>();
                // Barcode misses for label photos; never the real Open Food Facts from a test.
                s.AddSingleton<Plate.Core.Nutrition.IFoodDatabase, Plate.Web.Tests.FakeFoodDatabase>();
            });
            aiBaseUrl = StartOnLoopback(aiFactory);
        }

        return aiBaseUrl;
    }

    private static async Task<IPlaywright> StartPlaywrightAsync()
    {
        var playwright = await Microsoft.Playwright.Playwright.CreateAsync();
        // The browsers outlive every fixture; close them with the test run so no browser process is left behind.
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            Task<IBrowser>[] launched;
            lock (Browsers)
            {
                launched = [.. Browsers.Values];
            }

            foreach (var browser in launched.Where(b => b.IsCompletedSuccessfully))
            {
                browser.Result.CloseAsync().Wait(TimeSpan.FromSeconds(5));
            }

            playwright.Dispose();
        };
        return playwright;
    }

    public async Task DisposeAsync()
    {
        if (factory is not null)
        {
            await factory.DisposeAsync();
        }

        if (aiFactory is not null)
        {
            await aiFactory.DisposeAsync();
        }

        await db.DisposeAsync();
    }

    private static Task<IBrowser> BrowserAsync(string name)
    {
        lock (Browsers)
        {
            if (!Browsers.TryGetValue(name, out var browser))
            {
                browser = LaunchAsync(name);
                Browsers[name] = browser;
            }

            return browser;
        }
    }

    private static async Task<IBrowser> LaunchAsync(string name)
    {
        // Downloads the browser on the first run only; later runs find it in the Playwright cache.
        var exit = await Task.Run(() => Microsoft.Playwright.Program.Main(["install", "--only-shell", name]));
        if (exit != 0)
        {
            throw new InvalidOperationException($"Playwright browser install failed with exit code {exit}.");
        }

        var playwright = await Playwright.Value;
        var type = name == WebKit ? playwright.Webkit : playwright.Chromium;
        // Chromium's fake microphone plays a tone, so voice input can record without a device or a permission prompt.
        return await type.LaunchAsync(new()
        {
            Headless = true,
            Args = name == Chromium ? ["--use-fake-device-for-media-stream", "--use-fake-ui-for-media-stream"] : [],
        });
    }

    /// <summary>A phone-sized page (390 px unless given), in English unless <paramref name="locale"/> says otherwise.
    /// <paramref name="desktop"/> makes it a desktop browser instead: a mouse, no touch, no mobile viewport.</summary>
    public async Task<Phone> PhoneAsync(string browserName, int width = 390, string locale = "en-GB", bool ai = false, bool desktop = false)
    {
        var browser = await BrowserAsync(browserName);
        var context = await browser.NewContextAsync(new()
        {
            BaseURL = ai ? AiBaseUrl : BaseUrl,
            ViewportSize = new() { Width = width, Height = 844 },
            // WebKit draws on the processor here, and at a phone's density that took a third of each test's time. None of
            // its tests looks at pixels, and the layout differs only by its hairlines: 1 px instead of a third of one.
            DeviceScaleFactor = browserName == WebKit ? 1 : desktop ? 2 : 3,
            // Chromium and WebKit both support mobile emulation (meta viewport, touch events).
            IsMobile = !desktop,
            HasTouch = !desktop,
            Locale = locale,
            ColorScheme = ColorScheme.Dark,
        });
        if (Phone.TraceDirectory is not null)
        {
            await context.Tracing.StartAsync(new() { Screenshots = true, Snapshots = true });
        }
        var page = await context.NewPageAsync();
        return new Phone(this, browserName, context, page);
    }

    /// <summary>A new onboarded account, signed in on a new phone.</summary>
    public async Task<Phone> SignedInPhoneAsync(string browserName, int width = 390, string locale = "en-GB", bool ai = false)
    {
        var (email, password) = await App.CreateUserAsync();
        var phone = await PhoneAsync(browserName, width, locale, ai);
        await phone.SignInDirectlyAsync(email, password);
        phone.Email = email;
        return phone;
    }

    /// <summary>The id of the account signed in on <paramref name="phone"/>.</summary>
    public async Task<string> UserIdAsync(Phone phone)
    {
        await using var db = Db.CreateContext(null);
        return await db.Users.Where(u => u.Email == phone.Email).Select(u => u.Id).SingleAsync();
    }

    private static string StartOnLoopback(AppFactory app)
    {
        app.UseKestrel(0);
        app.StartServer();
        // Keep localhost as the browser origin for the passkey tests.
        return new UriBuilder(app.ClientOptions.BaseAddress) { Host = "localhost" }.Uri.AbsoluteUri;
    }
}

