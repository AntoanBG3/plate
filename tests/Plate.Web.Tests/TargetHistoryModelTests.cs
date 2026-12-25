using FluentAssertions;
using Plate.Web.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace Plate.Web.Tests;

public class TargetHistoryModelTests
{
    private static AppDbContext Offline(ServiceProvider identity) =>
        new(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=unused;Username=unused;Password=unused")
            .UseApplicationServiceProvider(identity).Options, new FixedCurrentUser(null));

    private static ServiceProvider Identity() => new ServiceCollection()
        .Configure<IdentityOptions>(o => o.Stores.SchemaVersion = IdentitySchemaVersions.Version3)
        .BuildServiceProvider();

    [Fact]
    public void The_snapshot_matches_the_runtime_model()
    {
        using var identity = Identity();
        using var db = Offline(identity);

        db.Database.HasPendingModelChanges().Should().BeFalse();
    }
}
