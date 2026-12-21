using FluentAssertions;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Web.Data;
using Plate.Web.Data.Seed;
using Plate.Web.Features.Food;
using Plate.Web.Integrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Plate.Web.Tests;

/// <summary>Fiber and saturated fat that databases seeded earlier lack are filled at startup (SPEC 6.3).</summary>
public class MissingFiberTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string Beef = "Beef, ground, 80% lean meat / 20% fat, raw";
    private const string Sirene = "Бяло саламурено сирене краве";
    private static readonly DateOnly Day = new(2026, 12, 1);

    private static IQueryable<FoodItem> Usda(AppDbContext db, string name) =>
        db.FoodItems.IgnoreQueryFilters().AsNoTracking().Where(f => f.Source == FoodSource.Usda && f.OwnerUserId == null && f.Name == name);

    /// <summary>A database of its own with every seed, and the given foods' fiber and saturated fat forgotten, as an older CSV left them.</summary>
    private async Task<string> OlderDatabaseAsync(params string[] forgotten)
    {
        var connection = await fixture.NewDatabaseAsync($"fiber_{Guid.NewGuid():N}");
        await StartAsync(connection);
        await using var db = fixture.CreateContext(null, connection);
        await db.FoodItems.IgnoreQueryFilters().Where(f => f.Source == FoodSource.Usda && forgotten.Contains(f.Name))
            .ExecuteUpdateAsync(u => u.SetProperty(f => f.FiberPer100g, (decimal?)null).SetProperty(f => f.SaturatedFatPer100g, (decimal?)null));
        return connection;
    }

    /// <summary>What the app does at startup; returns its fixups log line.</summary>
    private async Task<string> StartAsync(string connection)
    {
        var logs = new LogCapture();
        await using var db = fixture.CreateContext(null, connection);
        await StartupData.PrepareAsync(db, new ConfigurationBuilder().Build(), AppContext.BaseDirectory, logs.CreateLogger("app"), default);
        return logs.Starting("Startup fixups: ").Single().Text;
    }

    [Theory]
    [InlineData(Beef, 0.0)]
    [InlineData("Chicken, breast, boneless, skinless, raw", 0.0)]
    [InlineData("Cheese, cheddar", 0.0)]
    [InlineData("Raspberries, raw", 6.5)]
    [InlineData("Blueberries, raw", 2.4)]
    [InlineData("Celery, raw", 1.6)]
    [InlineData("Oats, whole grain, rolled, old fashioned", 10.42)]
    [InlineData("Bananas, ripe and slightly ripe, raw", 1.7)]
    [InlineData("Mollusks, clam, mixed species, cooked, breaded and fried", null)]
    [InlineData("Sausage, pork, chorizo, link or ground, cooked, pan-fried", null)]
    [InlineData("Lettuce, iceberg, raw", null)]
    [InlineData("Potatoes, russet, without skin, raw", null)]
    [InlineData("Apple juice, with added vitamin C, from concentrate, shelf stable", null)]
    public async Task The_shipped_USDA_foods_say_zero_only_where_there_is_no_fiber(string name, double? fiber)
    {
        await using var db = fixture.CreateContext(null);

        (await Usda(db, name).Select(f => f.FiberPer100g).SingleAsync()).Should().Be((decimal?)fiber);
    }

    [Fact]
    public async Task A_database_seeded_before_gets_the_missing_USDA_values_and_keeps_those_it_has()
    {
        const string garlic = "Garlic, raw", blueberries = "Blueberries, raw", lettuce = "Lettuce, iceberg, raw";
        var connection = await OlderDatabaseAsync(Beef, "Raspberries, raw", blueberries);
        var userId = Guid.NewGuid().ToString();
        await using (var db = fixture.CreateContext(null, connection))
        {
            // Half known: only the unknown half is filled. And a value corrected by hand differs from the CSV's.
            await db.FoodItems.IgnoreQueryFilters().Where(f => f.Name == garlic).ExecuteUpdateAsync(u => u.SetProperty(f => f.SaturatedFatPer100g, (decimal?)null));
            await db.FoodItems.IgnoreQueryFilters().Where(f => f.Name == blueberries).ExecuteUpdateAsync(u => u.SetProperty(f => f.FiberPer100g, 3.3m));
            db.Users.Add(new AppUser { Id = userId, UserName = userId });
            db.FoodItems.Add(new FoodItem { Name = Beef, OwnerUserId = userId, AddedByUserId = userId, Source = FoodSource.Manual, KcalPer100g = 250, ProteinPer100g = 17, FatPer100g = 20 });
            await db.SaveChangesAsync();
        }

        await StartAsync(connection);

        await using var check = fixture.CreateContext(null, connection);
        (await Usda(check, Beef).SingleAsync()).Should().Match<FoodItem>(f => f.FiberPer100g == 0 && f.SaturatedFatPer100g == 6.84m && f.KcalPer100g == 247.8m);
        (await Usda(check, "Raspberries, raw").SingleAsync()).Should().Match<FoodItem>(f => f.FiberPer100g == 6.5m && f.SaturatedFatPer100g == 0.02m);
        (await Usda(check, garlic).SingleAsync()).Should().Match<FoodItem>(f => f.FiberPer100g == 2.7m && f.SaturatedFatPer100g == 0.09m);
        (await Usda(check, blueberries).SingleAsync()).Should().Match<FoodItem>(f => f.FiberPer100g == 3.3m && f.SaturatedFatPer100g == 0.03m);
        (await Usda(check, lettuce).SingleAsync()).FiberPer100g.Should().BeNull();
        (await check.FoodItems.IgnoreQueryFilters().SingleAsync(f => f.OwnerUserId == userId)).Should().Match<FoodItem>(f => f.FiberPer100g == null && f.SaturatedFatPer100g == null);
    }
}
