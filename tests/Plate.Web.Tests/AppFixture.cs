namespace Plate.Web.Tests;

/// <summary>
/// One app for a whole test class, on the class's own database. xUnit makes a new instance of the class for every test, so
/// an app in a field starts once per test. Only for classes that use the app as it comes and whose tests each sign in an
/// account of their own: they share its memory cache and rate limits.
/// </summary>
public sealed class AppFixture : IAsyncLifetime
{
    private AppFactory? app;

    public PostgresFixture Db { get; } = new();

    public AppFactory App => app ?? throw new InvalidOperationException("Not started.");

    public async Task InitializeAsync()
    {
        await Db.InitializeAsync();
        // Every test of the class signs in to this app, and by default it takes 30 sign-ins in 15 minutes.
        app = new AppFactory(Db, settings: new Dictionary<string, string?> { ["RateLimits:LoginGlobalPerWindow"] = "10000" });
    }

    public async Task DisposeAsync()
    {
        try
        {
            if (app is not null)
            {
                await app.DisposeAsync();
            }
        }
        finally
        {
            await Db.DisposeAsync();
        }
    }
}
