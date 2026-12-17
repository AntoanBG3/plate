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
    public void The_snapshot_matches_the_runtime_model_and_the_migration_only_adds_the_history_table()
    {
        using var identity = Identity();
        using var db = Offline(identity);

        db.Database.HasPendingModelChanges().Should().BeFalse();
        var sql = db.GetService<IMigrator>().GenerateScript("UsualFoods", "DailyNutritionTargets");
        sql.Should().Contain("CREATE TABLE \"NutritionTargetDays\"")
            .And.Contain("ON DELETE CASCADE").And.NotContain("DROP TABLE");
    }

    [Fact]
    public void The_weight_increase_migration_copies_template_values_before_dropping_the_column()
    {
        using var identity = Identity();
        using var db = Offline(identity);

        var sql = db.GetService<IMigrator>().GenerateScript("DefaultWorkingSets", "MoveWeightIncrementToExerciseSettings");
        var add = sql.IndexOf("ALTER TABLE \"ExerciseSettings\" ADD \"WeightIncrementKg\" numeric(6,2)", StringComparison.Ordinal);
        var copy = sql.IndexOf("INSERT INTO \"ExerciseSettings\"", StringComparison.Ordinal);
        var drop = sql.IndexOf("ALTER TABLE \"TemplateExercises\" DROP COLUMN \"WeightIncrementKg\"", StringComparison.Ordinal);
        add.Should().BeGreaterThan(-1);
        copy.Should().BeGreaterThan(add);
        drop.Should().BeGreaterThan(copy);
        sql.Should().NotContain("DROP TABLE");
    }
}
