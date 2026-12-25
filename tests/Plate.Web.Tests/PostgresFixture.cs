using Plate.Core.Domain;
using Plate.Web.Data;
using Plate.Web.Data.Seed;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Plate.Web.Tests;

/// <summary>
/// A database of its own for each test class (or E2E fixture), so classes can run in parallel without seeing each
/// other's rows. One Postgres 18 container serves the whole test run: the first fixture prepares the <c>gym</c>
/// database as the app does at startup, and every fixture gets a copy of it made with CREATE DATABASE ... TEMPLATE.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    // Started once per test process; Testcontainers' reaper removes the container when the process ends.
    private static readonly Lazy<Task<PostgreSqlContainer>> Shared = new(StartAsync);

    // The schema without the seeds, for tests that look at what a start does to a few rows of their own.
    private static readonly Lazy<Task> Migrated = new(MigrateTemplateAsync);
    private const string MigratedTemplate = "gym_migrated";

    // One copy at a time: CREATE DATABASE fails while anything else is using the template.
    private static readonly SemaphoreSlim Copying = new(1, 1);

    private static async Task<PostgreSqlContainer> StartAsync()
    {
        var container = new PostgreSqlBuilder("postgres:18")
            .WithDatabase("gym")
            .WithUsername("gym")
            .WithPassword("gym-test")
            // A throwaway database: skip waiting for disk on every commit. Room for every class's connection pool.
            .WithCommand("-c", "fsync=off", "-c", "synchronous_commit=off", "-c", "full_page_writes=off", "-c", "max_connections=500")
            // The server's Docker logs to the system journal by default; this container's log should go when it does.
            .WithCreateParameterModifier(p => p.HostConfig!.LogConfig = new Docker.DotNet.Models.LogConfig { Type = "json-file" })
            .Build();
        await container.StartAsync();
        await using (var db = Context(container.GetConnectionString(), null))
        {
            // The app's own startup step, so matching sees the same shared foods as on the server (parse regression cases)
            // and an app on a copy has nothing left to do (AppFactory).
            await StartupData.PrepareAsync(db, new ConfigurationBuilder().Build(), AppContext.BaseDirectory, NullLogger.Instance, CancellationToken.None);
            // What autovacuum does on a real server: statistics for the query planner, and new names merged into the
            // trigram indexes. Without them the food search tests took two to three times as long, until autovacuum
            // happened to run.
            await db.Database.ExecuteSqlRawAsync("VACUUM ANALYZE");
        }

        // Pooled connections to the template would make every copy fail.
        NpgsqlConnection.ClearAllPools();
        return container;
    }

    private static async Task MigrateTemplateAsync()
    {
        var container = await Shared.Value;
        await ExecuteAsync(container, $"CREATE DATABASE {MigratedTemplate}");
        var connection = new NpgsqlConnectionStringBuilder(container.GetConnectionString()) { Database = MigratedTemplate }.ConnectionString;
        await using (var db = Context(connection, null))
        {
            await db.Database.MigrateAsync();
        }

        // A pooled connection to the template would make every copy fail.
        NpgsqlConnection.ClearPool(new NpgsqlConnection(connection));
    }

    private static async Task ExecuteAsync(PostgreSqlContainer container, string sql)
    {
        await using var admin = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(container.GetConnectionString()) { Database = "postgres" }.ConnectionString);
        await admin.OpenAsync();
        await using var command = new NpgsqlCommand(sql, admin);
        await command.ExecuteNonQueryAsync();
    }

    private readonly List<(string Name, string ConnectionString)> created = [];

    public string ConnectionString { get; private set; } = "";

    public async Task InitializeAsync() => ConnectionString = await CopyAsync("gym");

    /// <summary>
    /// One more database for a test that can't share the class's: migrated and seeded as the app does at startup, or with
    /// the tables only. A copy takes a tenth of a second; preparing an empty one (<see cref="NewDatabaseAsync"/>) takes
    /// seconds, so that is for tests of the migrations and of the first start. Give an app on a copy the setting
    /// <c>Startup:PrepareData</c> = false.
    /// </summary>
    public async Task<string> CopyDatabaseAsync(bool seeded = true)
    {
        if (!seeded)
        {
            await Migrated.Value;
        }

        return await CopyAsync(seeded ? "gym" : MigratedTemplate);
    }

    private async Task<string> CopyAsync(string template)
    {
        var container = await Shared.Value;
        var name = $"t_{Guid.NewGuid():N}";
        await Copying.WaitAsync();
        try
        {
            await ExecuteAsync(container, $"CREATE DATABASE {name} TEMPLATE {template}");
        }
        finally
        {
            Copying.Release();
        }

        var connection = new NpgsqlConnectionStringBuilder(container.GetConnectionString()) { Database = name }.ConnectionString;
        created.Add((name, connection));
        return connection;
    }

    /// <summary>Returns once a statement in this class's database waits for another transaction, so a test can race two on purpose.</summary>
    public async Task WaitForLockAsync()
    {
        await using var db = CreateContext(null);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (await db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'").SingleAsync(limit.Token) == 0)
        {
            await Task.Delay(20, limit.Token);
        }
    }

    public async Task DisposeAsync()
    {
        if (created.Count == 0 || !Shared.IsValueCreated || !Shared.Value.IsCompletedSuccessfully)
        {
            return;
        }

        var container = Shared.Value.Result;
        var server = new NpgsqlConnectionStringBuilder(container.GetConnectionString()) { Database = "postgres" }.ConnectionString;
        foreach (var (name, connStr) in created)
        {
            NpgsqlConnection.ClearPool(new NpgsqlConnection(connStr));
            await using var admin = new NpgsqlConnection(server);
            await admin.OpenAsync();
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS {name} WITH (FORCE)", admin);
            await drop.ExecuteNonQueryAsync();
        }

        created.Clear();
    }

    // Identity builds its tables from IdentityOptions in the application services; give contexts made here the
    // same schema version as the app (Version 3, with passkeys) so the model matches the migrations.
    private static readonly IServiceProvider IdentityServices = new ServiceCollection()
        .Configure<IdentityOptions>(o => o.Stores.SchemaVersion = IdentitySchemaVersions.Version3)
        .BuildServiceProvider();

    public AppDbContext CreateContext(string? userId, string? connectionString = null, params IInterceptor[] interceptors) => Context(connectionString ?? ConnectionString, userId, interceptors);

    private static AppDbContext Context(string connectionString, string? userId, params IInterceptor[] interceptors) =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connectionString).UseApplicationServiceProvider(IdentityServices).AddInterceptors(interceptors).Options,
            new FixedCurrentUser(userId));

    /// <summary>A new empty database in the shared container, for tests that need their own (migrations, seeding).</summary>
    public async Task<string> NewDatabaseAsync(string name)
    {
        var server = new NpgsqlConnectionStringBuilder(ConnectionString) { Database = "postgres" }.ConnectionString;
        await using (var admin = new NpgsqlConnection(server))
        {
            await admin.OpenAsync();
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS {name} WITH (FORCE)", admin);
            await drop.ExecuteNonQueryAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {name}", admin);
            await create.ExecuteNonQueryAsync();
        }

        var connStr = new NpgsqlConnectionStringBuilder(ConnectionString) { Database = name }.ConnectionString;
        created.Add((name, connStr));
        return connStr;
    }

    /// <summary>Inserts a user and profile directly, bypassing Identity, for service-level tests.</summary>
    public async Task<string> CreateUserAsync()
    {
        var id = Guid.NewGuid().ToString();
        await using var db = CreateContext(null);
        db.Users.Add(new AppUser { Id = id, UserName = $"{id}@test", Email = $"{id}@test", NormalizedUserName = $"{id}@TEST", NormalizedEmail = $"{id}@TEST" });
        db.Profiles.Add(new UserProfile { UserId = id, DisplayName = "Test" });
        await db.SaveChangesAsync();
        return id;
    }
}
