using System.Data.Common;
using System.Text;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Plate.Core.Domain;
using Plate.Web.Data;
using Plate.Web.Features.Food;

namespace Plate.Web.Tests;

public class FoodSearchIndexTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static FoodSearchIndex NewIndex() => new(NullLogger<FoodSearchIndex>.Instance);

    [Fact]
    public async Task Migration_creates_and_drops_food_items_version_table_and_trigger()
    {
        var connection = await fixture.NewDatabaseAsync("food_items_version_migration");
        await using (var db = fixture.CreateContext(null, connection))
        {
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync("AddPlanBeforeChange");
            (await VersionTableExistsAsync(db)).Should().BeFalse();

            await migrator.MigrateAsync();
            (await VersionTableExistsAsync(db)).Should().BeTrue();
            (await VersionAsync(db)).Should().Be(1);

            var item = new FoodItem { Name = "Trigger test apple", Source = FoodSource.Manual };
            db.FoodItems.Add(item);
            await db.SaveChangesAsync();
            var afterInsert = await VersionAsync(db);
            afterInsert.Should().BeGreaterThan(1);

            item.Name = "Trigger test green apple";
            await db.SaveChangesAsync();
            var afterUpdate = await VersionAsync(db);
            afterUpdate.Should().BeGreaterThan(afterInsert);

            db.FoodItems.Remove(item);
            await db.SaveChangesAsync();
            var afterDelete = await VersionAsync(db);
            afterDelete.Should().BeGreaterThan(afterUpdate);

            await db.Database.ExecuteSqlRawAsync("""TRUNCATE TABLE "FoodItems" CASCADE""");
            (await VersionAsync(db)).Should().BeGreaterThan(afterDelete);

            await migrator.MigrateAsync("AddPlanBeforeChange");
            (await VersionTableExistsAsync(db)).Should().BeFalse();
            (await TriggerExistsAsync(db)).Should().BeFalse();
            (await FunctionExistsAsync(db)).Should().BeFalse();

            await migrator.MigrateAsync();
            (await VersionTableExistsAsync(db)).Should().BeTrue();
            (await VersionAsync(db)).Should().Be(1);
        }
    }

    [Fact]
    public async Task In_memory_search_matches_sql_across_english_bulgarian_brands_picker_and_shared_by_name()
    {
        var userA = await fixture.CreateUserAsync();
        var userB = await fixture.CreateUserAsync();
        await using var db = fixture.CreateContext(userA);

        // Add own foods, foreign private foods, shared-by-other foods, recipes, brands, ties, and accented names.
        db.FoodItems.AddRange(
            new FoodItem { Name = "Chicken family bowl", NameBg = "Домашно пиле", OwnerUserId = userA, Source = FoodSource.Manual, Category = FoodCategory.Dishes, KcalPer100g = 150 },
            new FoodItem { Name = "Chicken secret bowl", NameBg = "Тайно пиле", OwnerUserId = userB, Source = FoodSource.Manual, Category = FoodCategory.Dishes, KcalPer100g = 160 },
            new FoodItem { Name = "Chicken curry recipe", NameBg = "Пилешко къри", OwnerUserId = userA, Source = FoodSource.Recipe, Category = FoodCategory.Dishes, KcalPer100g = 140 },
            new FoodItem { Name = "Shared chicken wrap", OwnerUserId = null, AddedByUserId = userB, Source = FoodSource.Manual, Category = FoodCategory.Dishes, KcalPer100g = 210 },
            new FoodItem { Name = "My shared chicken bar", OwnerUserId = null, AddedByUserId = userA, Source = FoodSource.Manual, Category = FoodCategory.SweetsAndSnacks, KcalPer100g = 220 },
            new FoodItem { Name = "Greek Yogurt 2%", NameBg = "Гръцко кисело мляко 2%", Brand = "Olympus", Source = FoodSource.OpenFoodFacts, Category = FoodCategory.DairyAndEggs, KcalPer100g = 73 },
            new FoodItem { Name = "Vanilla Skyr", NameBg = null, Brand = "Milbona", Source = FoodSource.OpenFoodFacts, Category = FoodCategory.DairyAndEggs, KcalPer100g = 62 },
            new FoodItem { Name = "Crème Brûlée Éclair", NameBg = "Крем брюле еклер", Brand = "Café Paris", Source = FoodSource.OpenFoodFacts, Category = FoodCategory.SweetsAndSnacks, KcalPer100g = 310 },
            new FoodItem { Name = "Parity tie food A", Source = FoodSource.Usda, Category = FoodCategory.SweetsAndSnacks, KcalPer100g = 100 },
            new FoodItem { Name = "Parity tie food B", Source = FoodSource.Usda, Category = FoodCategory.SweetsAndSnacks, KcalPer100g = 100 });
        await db.SaveChangesAsync();

        var index = NewIndex();
        var currentUser = new FixedCurrentUser(userA);
        var sql = new FoodItemService(db, currentUser, new FakeFoodDatabase());
        var mem = new FoodItemService(db, currentUser, new FakeFoodDatabase(), index);

        string[] queries =
        [
            "ch",
            "пи",
            "chicken",
            "chicken breast",
            "oats",
            "banana, raw",
            "rice cooked",
            "cottage cheese",
            "пиле",
            "мляко",
            "бял ориз",
            "кисело мляко 2%",
            "кашкавал",
            "банан",
            "мандарина",
            "кафе",
            "boza",
            "twix",
            "нутела",
            "olympus yogurt",
            "olympus кисело мляко",
            "milbona skyr",
            "café paris éclair",
            "café paris крем",
            "crème brûlée",
            "parity tie food",
            "cheese",
            "yogurt",
            "spageti",
            "--",
        ];

        foreach (var q in queries)
        {
            foreach (var minScore in new[] { 0.3, 0.5, 0.8, 1.0 })
            {
                foreach (var includeBrand in new[] { false, true })
                {
                    var expected = await sql.SearchAsync(q, 50, minScore, default, includeBrand);
                    var actual = await mem.SearchAsync(q, 50, minScore, default, includeBrand);
                    AssertMatchesEqual(actual, expected, $"SearchAsync({q}, minScore={minScore}, includeBrand={includeBrand})");
                }
            }

            foreach (var excludeRecipes in new[] { false, true })
            {
                foreach (var category in new FoodCategory?[] { null, FoodCategory.DairyAndEggs, FoodCategory.Dishes })
                {
                    var expected = await sql.SearchForPickerAsync(q, 20, default, excludeRecipes, category);
                    var actual = await mem.SearchForPickerAsync(q, 20, default, excludeRecipes, category);
                    AssertMatchesEqual(actual, expected, $"SearchForPickerAsync({q}, excludeRecipes={excludeRecipes}, category={category})");
                }
            }
        }

        // Verify SharedByName parity across USDA, Reference, and missing names.
        SharedFoodName[] sharedNames =
        [
            new(FoodSource.Usda, "Bananas, raw"),
            new(FoodSource.Usda, "Apples, raw, with skin"),
            new(FoodSource.Reference, "Кисело мляко"),
            new(FoodSource.Usda, "Definitely missing food name"),
        ];
        var expectedShared = await sql.SharedByNameAsync(sharedNames, default);
        var actualShared = await mem.SharedByNameAsync(sharedNames, default);
        actualShared.Keys.Should().BeEquivalentTo(expectedShared.Keys);
        foreach (var key in expectedShared.Keys)
        {
            actualShared[key].Should().Be(expectedShared[key]);
        }
    }

    [Fact]
    public async Task Trigger_invalidates_index_on_insert_update_and_delete()
    {
        var user = await fixture.CreateUserAsync();
        await using var db = fixture.CreateContext(user);
        var index = NewIndex();
        var foods = new FoodItemService(db, new FixedCurrentUser(user), new FakeFoodDatabase(), index);
        var tag1 = Guid.NewGuid().ToString("N")[..8];
        var tag2 = Guid.NewGuid().ToString("N")[..8];
        var tag3 = Guid.NewGuid().ToString("N")[..8];

        // Warm up the index before any changes.
        (await foods.SearchAsync($"qalpha{tag1}", 10, 0.5, default)).Should().BeEmpty();
        var v0 = (await index.CurrentAsync(db, default)).Version;

        // Insert
        var item = new FoodItem { Name = $"Qalpha{tag1} bar", OwnerUserId = user, Source = FoodSource.Manual, KcalPer100g = 350 };
        db.FoodItems.Add(item);
        await db.SaveChangesAsync();

        var afterInsert = await foods.SearchAsync($"qalpha{tag1}", 10, 0.5, default);
        afterInsert.Should().ContainSingle(f => f.Id == item.Id);
        var v1 = (await index.CurrentAsync(db, default)).Version;
        v1.Should().BeGreaterThan(v0);

        // Update via SaveChanges
        item.Name = $"Wbravo{tag2} shake";
        await db.SaveChangesAsync();

        (await foods.SearchAsync($"qalpha{tag1}", 10, 0.5, default)).Should().NotContain(f => f.Id == item.Id);
        (await foods.SearchAsync($"wbravo{tag2}", 10, 0.5, default)).Should().ContainSingle(f => f.Id == item.Id);
        var v2 = (await index.CurrentAsync(db, default)).Version;
        v2.Should().BeGreaterThan(v1);

        // Update via ExecuteUpdateAsync (bypasses EF change tracker, hits SQL trigger directly)
        await db.FoodItems.Where(f => f.Id == item.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(f => f.Name, $"Xcharlie{tag3} cup"));

        (await foods.SearchAsync($"wbravo{tag2}", 10, 0.5, default)).Should().NotContain(f => f.Id == item.Id);
        (await foods.SearchAsync($"xcharlie{tag3}", 10, 0.5, default)).Should().ContainSingle(f => f.Id == item.Id);
        var v3 = (await index.CurrentAsync(db, default)).Version;
        v3.Should().BeGreaterThan(v2);

        // Delete
        db.FoodItems.Remove(item);
        await db.SaveChangesAsync();

        (await foods.SearchAsync($"xcharlie{tag3}", 10, 0.5, default)).Should().NotContain(f => f.Id == item.Id);
        (await index.CurrentAsync(db, default)).Version.Should().BeGreaterThan(v3);
    }

    [Fact]
    public async Task Uncommitted_transaction_falls_back_to_sql_and_sees_uncommitted_food()
    {
        var user = await fixture.CreateUserAsync();
        await using var db = fixture.CreateContext(user);
        await using var outsideDb = fixture.CreateContext(user);
        var index = NewIndex();
        var foods = new FoodItemService(db, new FixedCurrentUser(user), new FakeFoodDatabase(), index);
        var outsideFoods = new FoodItemService(outsideDb, new FixedCurrentUser(user), new FakeFoodDatabase(), index);
        var tag = Guid.NewGuid().ToString("N")[..8];

        // Warm up the index outside any transaction.
        await foods.SearchAsync("banana", 5, 0.5, default);

        await using var tx = await db.Database.BeginTransactionAsync();
        var item = new FoodItem { Name = $"Zztxonly{tag} smoothie", OwnerUserId = user, Source = FoodSource.Manual, KcalPer100g = 90 };
        db.FoodItems.Add(item);
        await db.SaveChangesAsync();

        // Inside the uncommitted transaction: SQL fallback finds the uncommitted row in Search, Picker, and RunInSearchScopeAsync.
        (await foods.SearchAsync($"zztxonly{tag}", 10, 0.5, default)).Should().ContainSingle(f => f.Id == item.Id);
        (await foods.SearchForPickerAsync($"zztxonly{tag}", 10, default)).Should().ContainSingle(f => f.Id == item.Id);
        var scoped = await foods.RunInSearchScopeAsync(() => foods.SearchAsync($"zztxonly{tag}", 10, 0.5, default), default);
        scoped.Should().ContainSingle(f => f.Id == item.Id);

        // Outside the transaction: the uncommitted row is not visible.
        (await outsideFoods.SearchAsync($"zztxonly{tag}", 10, 0.5, default)).Should().BeEmpty();

        await tx.RollbackAsync();
        (await foods.SearchAsync($"zztxonly{tag}", 10, 0.5, default)).Should().BeEmpty();
    }

    [Fact]
    public async Task Shared_index_enforces_user_isolation_and_by_other()
    {
        var userA = await fixture.CreateUserAsync();
        var userB = await fixture.CreateUserAsync();
        var tag = Guid.NewGuid().ToString("N")[..8];

        await using (var setup = fixture.CreateContext(null))
        {
            setup.FoodItems.AddRange(
                new FoodItem { Name = $"Zziso{tag} private A", Brand = $"BrandA{tag}", OwnerUserId = userA, AddedByUserId = userA, Source = FoodSource.Manual, KcalPer100g = 111 },
                new FoodItem { Name = $"Zziso{tag} private B", Brand = $"BrandB{tag}", OwnerUserId = userB, AddedByUserId = userB, Source = FoodSource.Manual, KcalPer100g = 222 },
                new FoodItem { Name = $"Zziso{tag} shared by B", OwnerUserId = null, AddedByUserId = userB, Source = FoodSource.Manual, KcalPer100g = 333 });
            await setup.SaveChangesAsync();
        }

        // Single shared index instance served to both users and an anonymous caller.
        var index = NewIndex();
        await using var dbA = fixture.CreateContext(userA);
        await using var dbB = fixture.CreateContext(userB);
        await using var dbAnon = fixture.CreateContext(null);
        var foodsA = new FoodItemService(dbA, new FixedCurrentUser(userA), new FakeFoodDatabase(), index);
        var foodsB = new FoodItemService(dbB, new FixedCurrentUser(userB), new FakeFoodDatabase(), index);
        var foodsAnon = new FoodItemService(dbAnon, new FixedCurrentUser(null), new FakeFoodDatabase(), index);

        foreach (var includeBrand in new[] { false, true })
        {
            var aResults = await foodsA.SearchAsync($"zziso{tag}", 20, 0.3, default, includeBrand);
            aResults.Should().Contain(f => f.Name.EndsWith("private A") && f.Own && !f.ByOther);
            aResults.Should().Contain(f => f.Name.EndsWith("shared by B") && !f.Own && f.ByOther);
            aResults.Should().NotContain(f => f.Name.EndsWith("private B"));

            var bResults = await foodsB.SearchAsync($"zziso{tag}", 20, 0.3, default, includeBrand);
            bResults.Should().Contain(f => f.Name.EndsWith("private B") && f.Own && !f.ByOther);
            bResults.Should().Contain(f => f.Name.EndsWith("shared by B") && !f.Own && !f.ByOther);
            bResults.Should().NotContain(f => f.Name.EndsWith("private A"));

            var anonResults = await foodsAnon.SearchAsync($"zziso{tag}", 20, 0.3, default, includeBrand);
            anonResults.Should().ContainSingle(f => f.Name.EndsWith("shared by B") && !f.Own && f.ByOther);
        }

        (await foodsA.SearchForPickerAsync($"zziso{tag}", 20, default)).Should().NotContain(f => f.Name.EndsWith("private B"));
        (await foodsB.SearchForPickerAsync($"zziso{tag}", 20, default)).Should().NotContain(f => f.Name.EndsWith("private A"));
    }

    [Fact]
    public void Long_name_and_brand_beyond_1024_trigrams_do_not_crash_brand_search()
    {
        var longBrand = string.Join(' ', Enumerable.Range(0, 140).Select(i => $"brnd{i:D3}"));
        var longName = string.Join(' ', Enumerable.Range(0, 140).Select(i => $"food{i:D3}"));
        var longNameBg = string.Join(' ', Enumerable.Range(0, 140).Select(i => $"храна{i:D3}"));
        var row = new FoodIndexRow
        {
            Id = 42,
            Name = longName,
            NameBg = longNameBg,
            Brand = longBrand,
            Source = "OpenFoodFacts",
        };

        var catalogue = new FoodCatalogue([row], version: 1);
        var query = $"{longBrand} food000 food001";
        var matches = catalogue.Search(query, take: 10, minScore: 0.3, ProductVariants.BrandTokens(query), userId: "");

        matches.Should().ContainSingle(m => m.Id == 42 && m.Score >= 0.3);
    }

    [Fact]
    public void Catalogue_handles_more_than_65535_distinct_trigrams_without_overflow()
    {
        // Generate 70,000 unique 3-char words from a 50-char Latin+Cyrillic alphabet (50^3 = 125,000),
        // giving > 70,000 distinct trigrams (> ushort.MaxValue) without overflow.
        const string alphabet = "abcdefghijklmnopqrstuvwxyzабвгдежзийклмнопрстуфхцч";
        var rows = new List<FoodIndexRow>(701);
        var sb = new StringBuilder(400);
        var id = 1;
        var tokenIndex = 0;
        for (var r = 0; r < 700; r++)
        {
            sb.Clear();
            for (var w = 0; w < 100; w++)
            {
                if (w > 0) sb.Append(' ');
                var n = tokenIndex++;
                sb.Append(alphabet[n % 50]);
                sb.Append(alphabet[(n / 50) % 50]);
                sb.Append(alphabet[(n / 2500) % 50]);
            }

            rows.Add(new FoodIndexRow { Id = id++, Name = sb.ToString(), Source = "Usda" });
        }

        // Target row placed last so its trigram IDs sit well above 65,535.
        rows.Add(new FoodIndexRow { Id = 99999, Name = "Кисело мляко високопротеиново", Source = "Reference" });

        var catalogue = new FoodCatalogue([.. rows], version: 1);
        catalogue.DistinctTrigrams.Should().BeGreaterThan(ushort.MaxValue);

        var search = catalogue.Search("високопротеиново", take: 5, minScore: 0.5, [], userId: "");
        search.Should().ContainSingle(m => m.Id == 99999);

        var picked = catalogue.Pick("кисело мляко", take: 5, excludeRecipes: false, category: "", FoodItemService.HeadForms("кисело мляко"), [], userId: "");
        picked.Should().ContainSingle(m => m.Id == 99999);
    }

    [Fact]
    public async Task Exact_word_similarity_boundaries_match_sql_in_memory()
    {
        var user = await fixture.CreateUserAsync();
        await using var db = fixture.CreateContext(user);
        var item = new FoodItem { Name = "two words", OwnerUserId = user, Source = FoodSource.Manual };
        db.FoodItems.Add(item);
        await db.SaveChangesAsync();

        var boundary = await db.Database.SqlQuery<double>($"SELECT word_similarity('word', 'two words')::float8 AS \"Value\"").SingleAsync();
        var foods = new FoodItemService(db, new FixedCurrentUser(user), new FakeFoodDatabase(), NewIndex());
        (await foods.SearchAsync("word", 120, boundary, default)).Should().Contain(x => x.Id == item.Id);
        (await foods.SearchAsync("word", 120, Math.BitIncrement(boundary), default)).Should().NotContain(x => x.Id == item.Id);
    }

    [Fact]
    public async Task Queries_outside_transactions_use_in_memory_index_without_running_sql_word_similarity()
    {
        var user = await fixture.CreateUserAsync();
        var counter = new QueryCounter();
        await using var db = fixture.CreateContext(user, null, counter);
        var index = NewIndex();
        var foods = new FoodItemService(db, new FixedCurrentUser(user), new FakeFoodDatabase(), index);

        // Cold search: checks version and loads FoodItems once, zero SQL word_similarity.
        var first = await foods.SearchAsync("chicken", 20, 0.5, default);
        first.Should().NotBeEmpty();
        counter.WordSimilarityQueries.Should().Be(0);
        counter.FullLoads.Should().Be(1);
        counter.VersionChecks.Should().BeGreaterThanOrEqualTo(1);

        // Warm searches: check version only, zero reloads and zero SQL word_similarity.
        counter.Reset();
        (await foods.SearchAsync("banana", 20, 0.5, default, includeBrand: true)).Should().NotBeEmpty();
        (await foods.SearchForPickerAsync("банан", 20, default)).Should().NotBeEmpty();
        counter.WordSimilarityQueries.Should().Be(0);
        counter.FullLoads.Should().Be(0);
        // The picker also looks up the plain food and shop products, each with a check of its own.
        counter.VersionChecks.Should().Be(4);

        // Search scope: checks version once for the whole batch and runs zero SQL word_similarity.
        counter.Reset();
        await foods.RunInSearchScopeAsync(async () =>
        {
            await foods.SearchAsync("oats", 20, 0.5, default);
            await foods.SearchAsync("rice", 20, 0.3, default);
            await foods.SearchAsync("oats", 20, 0.5, default);
            await foods.SharedByNameAsync([new SharedFoodName(FoodSource.Usda, "Bananas, raw")], default);
            return 0;
        }, default);
        counter.WordSimilarityQueries.Should().Be(0);
        counter.FullLoads.Should().Be(0);
        counter.VersionChecks.Should().Be(1);
    }

    [Fact]
    public async Task Di_wires_singleton_food_search_index_into_app()
    {
        await using var app = new AppFactory(fixture);
        var index1 = app.Services.GetRequiredService<FoodSearchIndex>();
        var index2 = app.Services.GetRequiredService<FoodSearchIndex>();
        index1.Should().BeSameAs(index2);

        var (client, _) = await app.SignedInClientAsync();
        var html = await client.GetStringAsync("/food/add?date=2026-09-28&meal=Lunch&tab=search&q=banana");
        html.Should().Contain("Bananas, raw");
    }

    private static void AssertMatchesEqual(List<FoodMatch> actual, List<FoodMatch> expected, string context)
    {
        actual.Should().HaveSameCount(expected, context);
        for (var i = 0; i < expected.Count; i++)
        {
            var a = actual[i];
            var e = expected[i];
            (a with { Score = 0 }).Should().Be(e with { Score = 0 }, "{0} item {1}", context, i);
            a.Score.Should().BeApproximately(e.Score, 1e-6, "{0} item {1} ({2})", context, i, e.Name);
        }
    }

    private static Task<long> VersionAsync(AppDbContext db) =>
        db.Database.SqlQuery<long>($"SELECT \"Version\" AS \"Value\" FROM \"FoodItemsVersion\"").SingleAsync();

    private static Task<bool> VersionTableExistsAsync(AppDbContext db) =>
        db.Database.SqlQuery<bool>($"""SELECT to_regclass('public."FoodItemsVersion"') IS NOT NULL AS "Value" """).SingleAsync();

    private static Task<bool> TriggerExistsAsync(AppDbContext db) =>
        db.Database.SqlQuery<bool>($"""SELECT EXISTS (SELECT 1 FROM pg_trigger WHERE tgname = 'food_items_changed' AND NOT tgisinternal) AS "Value" """).SingleAsync();

    private static Task<bool> FunctionExistsAsync(AppDbContext db) =>
        db.Database.SqlQuery<bool>($"""SELECT EXISTS (SELECT 1 FROM pg_proc WHERE proname = 'food_items_changed') AS "Value" """).SingleAsync();

    private sealed class QueryCounter : DbCommandInterceptor
    {
        public int WordSimilarityQueries { get; private set; }
        public int VersionChecks { get; private set; }
        public int FullLoads { get; private set; }

        public void Reset() => WordSimilarityQueries = VersionChecks = FullLoads = 0;

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            var sql = command.CommandText;
            if (sql.Contains("word_similarity(", StringComparison.Ordinal)) WordSimilarityQueries++;
            if (sql.Contains("\"FoodItemsVersion\"", StringComparison.Ordinal)) VersionChecks++;
            if (sql.Contains("FROM \"FoodItems\" ORDER BY \"Id\"", StringComparison.Ordinal)) FullLoads++;
            return ValueTask.FromResult(result);
        }
    }
}
