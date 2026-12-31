using FluentAssertions;
using Plate.Core.Domain;
using Plate.Web.Data.Seed;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Plate.Web.Tests;

public class FoodSeedTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    internal static string TempCsv(params string[] lines)
    {
        var path = Path.Combine(Path.GetTempPath(), $"gym-seed-{Guid.NewGuid():N}.csv");
        File.WriteAllLines(path, lines);
        return path;
    }

    // A maker's label page gives a barcode too; such a product must not be shown as, or refreshed from, Open Food Facts.
    [Fact]
    public async Task A_product_from_its_makers_page_is_not_credited_to_Open_Food_Facts()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        const string own = "3800000123457", listed = "3800000123464";
        var csv = TempCsv(
            "kind,barcode,name_bg,name_en,brand,kcal,protein,carbs,fat,serving_g,source,fiber,satfat,piece_g,basis,category",
            $"product,{own},Халва {tag},Halva {tag},Maker,560,14,45,36,,https://maker.example/halva,,,,label,SweetsAndSnacks",
            $"product,{listed},Тахан {tag},Tahini {tag},Maker,650,20,12,58,,https://world.openfoodfacts.org/product/{listed},,,,,NutsAndSeeds");
        for (var start = 0; start < 2; start++)
        {
            await using var db = fixture.CreateContext(null);
            await BgFoodSeed.SeedAsync(db, csv, default);
        }

        await using var check = fixture.CreateContext(null);
        var foods = check.FoodItems.IgnoreQueryFilters();
        (await foods.SingleAsync(f => f.Barcode == own)).Source.Should().Be(FoodSource.Reference);
        (await foods.SingleAsync(f => f.Barcode == listed)).Source.Should().Be(FoodSource.OpenFoodFacts);
    }

    [Fact]
    public async Task Bulgarian_foods_import_once_and_are_found_by_their_Bulgarian_name()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var barcode = "38" + Random.Shared.NextInt64(10_000_000_000, 99_999_999_999);
        var csv = TempCsv(
            "kind,barcode,name_bg,name_en,brand,kcal,protein,carbs,fat,serving_g,source",
            $"generic,,Баница {tag},Banitsa {tag},,233,11.1,21.4,11.4,,https://example.test/a https://example.test/b",
            $"product,{barcode},\"Кисело мляко {tag}, 3,6%\",,Верея,62,3.3,4.2,3.6,400,https://world.openfoodfacts.org/product/{barcode}");

        await using (var db = fixture.CreateContext(null))
        {
            await BgFoodSeed.SeedAsync(db, csv, default);
            await BgFoodSeed.SeedAsync(db, csv, default); // a second start adds nothing
        }

        await using var check = fixture.CreateContext(null);
        var generic = await check.FoodItems.IgnoreQueryFilters().Where(f => f.NameBg == $"Баница {tag}").ToListAsync();
        generic.Should().ContainSingle().Which.Should().Match<FoodItem>(f =>
            f.Name == $"Banitsa {tag}" && f.Source == FoodSource.Reference && f.OwnerUserId == null && f.Barcode == null && f.KcalPer100g == 233);
        var product = await check.FoodItems.IgnoreQueryFilters().SingleAsync(f => f.Barcode == barcode);
        product.Should().Match<FoodItem>(f => f.NameBg == $"Кисело мляко {tag}, 3,6%" && f.Brand == "Верея" && f.DefaultServingGrams == 400 && f.Source == FoodSource.OpenFoodFacts);

        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        (await s.Foods.SearchAsync($"баница {tag}", 5, 0.3, default)).Should().Contain(m => m.NameBg == $"Баница {tag}");
    }

    [Fact]
    public async Task A_private_food_with_a_seed_barcode_neither_blocks_the_shared_product_nor_gets_its_values()
    {
        // Private barcodes can repeat a shared one since Phase 13; the seed only looks at shared foods.
        var tag = Guid.NewGuid().ToString("N")[..8];
        var barcode = "38" + Random.Shared.NextInt64(10_000_000_000, 99_999_999_999);
        var userId = await fixture.CreateUserAsync();
        await using (var db = fixture.CreateContext(userId))
        {
            db.FoodItems.Add(new FoodItem { Name = $"My yogurt {tag}", OwnerUserId = userId, AddedByUserId = userId, Barcode = barcode, KcalPer100g = 60, Source = FoodSource.Manual });
            await db.SaveChangesAsync();
        }

        var csv = TempCsv(
            "kind,barcode,name_bg,name_en,brand,kcal,protein,carbs,fat,serving_g,source,fiber,satfat",
            $"product,{barcode},Кисело мляко {tag},,Верея,62,3.3,4.2,3.6,400,https://world.openfoodfacts.org/product/{barcode},0.5,2.3");

        await using (var db = fixture.CreateContext(null))
        {
            await BgFoodSeed.SeedAsync(db, csv, default);
        }

        await using var check = fixture.CreateContext(null);
        var rows = await check.FoodItems.IgnoreQueryFilters().Where(f => f.Barcode == barcode).ToListAsync();
        rows.Should().ContainSingle(f => f.OwnerUserId == null && f.Source == FoodSource.OpenFoodFacts && f.FiberPer100g == 0.5m);
        rows.Single(f => f.OwnerUserId == userId).Should().Match<FoodItem>(f => f.FiberPer100g == null && f.SaturatedFatPer100g == null);
    }

    [Fact]
    public async Task Products_seeded_with_their_Bulgarian_name_twice_get_the_English_one_and_changed_names_stay()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var codes = Enumerable.Range(0, 4).Select(_ => "38" + Random.Shared.NextInt64(10_000_000_000, 99_999_999_999)).ToArray();
        await using (var db = fixture.CreateContext(null))
        {
            db.FoodItems.AddRange(
                new FoodItem { Name = $"Спагети {tag}", NameBg = $"Спагети {tag}", Barcode = codes[0], Source = FoodSource.OpenFoodFacts, KcalPer100g = 350 },
                new FoodItem { Name = $"Bucatini {tag}", NameBg = $"Спагети {tag}", Barcode = codes[1], Source = FoodSource.OpenFoodFacts, KcalPer100g = 350 },
                new FoodItem { Name = $"Паста {tag}", NameBg = $"Паста {tag}", Barcode = codes[2], Source = FoodSource.OpenFoodFacts, KcalPer100g = 350 });
            await db.SaveChangesAsync();
        }

        var csv = TempCsv([
            "kind,barcode,name_bg,name_en,brand,kcal,protein,carbs,fat,serving_g,source",
            .. codes.Select(code => $"product,{code},Спагети {tag},Spaghetti {tag},,350,12,70,1.5,,https://world.openfoodfacts.org/product/{code}")]);
        await using (var db = fixture.CreateContext(null))
        {
            await BgFoodSeed.SeedAsync(db, csv, default);
        }

        await using var check = fixture.CreateContext(null);
        var names = await check.FoodItems.IgnoreQueryFilters().Where(f => codes.Contains(f.Barcode!)).ToDictionaryAsync(f => f.Barcode!, f => (f.Name, f.NameBg));
        names[codes[0]].Should().Be(($"Spaghetti {tag}", $"Спагети {tag}"));
        names[codes[1]].Should().Be(($"Bucatini {tag}", $"Спагети {tag}"), "its English name came from elsewhere");
        names[codes[2]].Should().Be(($"Паста {tag}", $"Паста {tag}"), "the translation is of another name");
        names[codes[3]].Should().Be(($"Spaghetti {tag}", $"Спагети {tag}"), "a new product is stored with both");
    }

    [Fact]
    public async Task Piece_weights_and_estimated_values_are_imported_and_filled_in_on_foods_seeded_before()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        await using (var db = fixture.CreateContext(null))
        {
            // Seeded by a file without the two columns: the serving was there, the piece weight and basis were not.
            db.FoodItems.Add(new FoodItem { Name = $"Pastry {tag}", NameBg = $"Закуска {tag}, Пекарна Лидл", Source = FoodSource.Reference, KcalPer100g = 233, ProteinPer100g = 7.6m, CarbsPer100g = 23.3m, FatPer100g = 11.9m, DefaultServingGrams = 90 });
            // Another file's dishes of the same names, with values of their own; the second one's energy happens to agree.
            db.FoodItems.Add(new FoodItem { Name = $"Stew {tag}", NameBg = $"Яхния {tag}", Source = FoodSource.Reference, KcalPer100g = 93 });
            db.FoodItems.Add(new FoodItem { Name = $"Sandwich {tag}", NameBg = $"Сандвич {tag}", Source = FoodSource.Reference, KcalPer100g = 272, ProteinPer100g = 10, CarbsPer100g = 33, FatPer100g = 11.1m, DefaultServingGrams = 210 });
            await db.SaveChangesAsync();
        }

        var csv = TempCsv(
            "kind,barcode,name_bg,name_en,brand,kcal,protein,carbs,fat,serving_g,source,fiber,satfat,piece_g,basis",
            $"generic,,\"Закуска {tag}, Пекарна Лидл\",Pastry {tag},Lidl,233,7.6,23.3,11.9,90,https://example.test (estimate),1.3,6.1,90,estimate",
            $"generic,,\"Кифла {tag}, Пекарна Лидл\",Roll {tag},Lidl,260,8,50,2,60,https://example.test,,,60,label",
            $"generic,,Хляб {tag},Bread {tag},,250,8,50,1,,https://example.test,,,,",
            $"generic,,Яхния {tag},Potato stew {tag},,84,1.4,12.1,3.6,350,https://example.test,,,150,estimate",
            $"generic,,Сандвич {tag},Sandwich with ham {tag},,272,14.6,26.4,11.8,155,https://example.test,,,155,estimate");
        await using (var db = fixture.CreateContext(null))
        {
            await BgFoodSeed.SeedAsync(db, csv, default);
            await BgFoodSeed.SeedAsync(db, csv, default);
        }

        await using var check = fixture.CreateContext(null);
        var foods = await check.FoodItems.IgnoreQueryFilters().Where(f => f.Name.EndsWith(tag)).ToDictionaryAsync(f => f.Name);
        foods.Should().HaveCount(5);
        foods[$"Pastry {tag}"].Should().Match<FoodItem>(f => f.PieceGrams == 90 && f.ValuesEstimated);
        foods[$"Roll {tag}"].Should().Match<FoodItem>(f => f.PieceGrams == 60 && !f.ValuesEstimated && f.DefaultServingGrams == 60);
        foods[$"Bread {tag}"].Should().Match<FoodItem>(f => f.PieceGrams == null && !f.ValuesEstimated);
        foods[$"Stew {tag}"].Should().Match<FoodItem>(f => f.KcalPer100g == 93 && f.PieceGrams == null && !f.ValuesEstimated && f.DefaultServingGrams == null);
        foods[$"Sandwich {tag}"].Should().Match<FoodItem>(f => f.PieceGrams == null && !f.ValuesEstimated && f.DefaultServingGrams == 210);
    }

    [Fact]
    public async Task Reference_foods_still_at_their_old_values_are_corrected_and_others_left_alone()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        await using (var db = fixture.CreateContext(null))
        {
            db.FoodItems.AddRange(
                new FoodItem { Name = "Strawberries, raw", NameBg = $"Ягоди {tag}", Source = FoodSource.Reference, KcalPer100g = 79, ProteinPer100g = 0.9m, CarbsPer100g = 17.4m, FatPer100g = 0.5m },
                new FoodItem { Name = "Mustard, prepared, yellow", NameBg = $"Горчица {tag}", Source = FoodSource.Reference, KcalPer100g = 148, ProteinPer100g = 6.8m, CarbsPer100g = 11.7m, FatPer100g = 8.2m },
                new FoodItem { Name = "Hand fixed", NameBg = $"Ягоди {tag}", Source = FoodSource.Reference, KcalPer100g = 33, ProteinPer100g = 0.7m, CarbsPer100g = 7.7m, FatPer100g = 0.3m });
            await db.SaveChangesAsync();
        }

        var fixes = TempCsv(
            "name_bg,old_kcal,name_en,kcal,protein,carbs,fat,fiber,satfat",
            $"Ягоди {tag},79,\"Strawberries, raw\",31,0.64,7.63,0.22,1.8,0.0",
            $"Горчица {tag},148,,148,6.8,11.7,8.2,,");
        await using (var db = fixture.CreateContext(null))
        {
            await DataFixups.RunAsync(db, default, fixes);
            await DataFixups.RunAsync(db, default, fixes); // a second start finds nothing to change
        }

        await using var check = fixture.CreateContext(null);
        var rows = await check.FoodItems.IgnoreQueryFilters().Where(f => f.NameBg!.EndsWith(tag)).ToListAsync();
        rows.Should().ContainSingle(f => f.Name == "Strawberries, raw").Which.Should().Match<FoodItem>(f => f.KcalPer100g == 31 && f.FiberPer100g == 1.8m && f.CarbsPer100g == 7.63m);
        rows.Should().ContainSingle(f => f.Name == "Hand fixed" && f.KcalPer100g == 33, "a food corrected since is not at its old energy");
        rows.Single(f => f.NameBg == $"Горчица {tag}").Name.Should().Be($"Горчица {tag}", "a product goes by its Bulgarian name once unlinked");
    }

    [Fact]
    public async Task A_retired_product_still_at_its_old_energy_is_removed_and_its_entries_keep_their_totals()
    {
        var userId = await fixture.CreateUserAsync();
        var (bad, corrected) = ("38" + Random.Shared.NextInt64(10_000_000_000, 99_999_999_999), "38" + Random.Shared.NextInt64(10_000_000_000, 99_999_999_999));
        await using (var db = fixture.CreateContext(null))
        {
            var muesli = new FoodItem { Name = "Мюсли", NameBg = "Мюсли", Barcode = bad, Source = FoodSource.OpenFoodFacts, KcalPer100g = 134, ProteinPer100g = 5, CarbsPer100g = 15, FatPer100g = 5.4m };
            db.FoodItems.AddRange(muesli,
                new FoodItem { Name = "Мюсли", NameBg = "Мюсли", Barcode = corrected, Source = FoodSource.OpenFoodFacts, KcalPer100g = 372, ProteinPer100g = 9, CarbsPer100g = 75, FatPer100g = 4 });
            db.FoodLog.Add(new FoodLogEntry { UserId = userId, Date = new DateOnly(2026, 11, 22), Description = "Мюсли", Grams = 50, Kcal = 67, ProteinG = 2.5m, FoodItem = muesli, CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }

        var retired = TempCsv("barcode,kcal,reason", $"{bad},134,per-portion values", $"{corrected},134,a row fixed since keeps its values");
        await using (var db = fixture.CreateContext(null))
        {
            await DataFixups.RunAsync(db, default, retiredProducts: retired);
            await DataFixups.RunAsync(db, default, retiredProducts: retired); // a second start finds nothing to change
        }

        await using var check = fixture.CreateContext(null);
        (await check.FoodItems.IgnoreQueryFilters().AnyAsync(f => f.Barcode == bad)).Should().BeFalse();
        (await check.FoodItems.IgnoreQueryFilters().AnyAsync(f => f.Barcode == corrected)).Should().BeTrue("it isn't at the retired energy");
        var entry = await check.FoodLog.IgnoreQueryFilters().SingleAsync(e => e.UserId == userId);
        (entry.FoodItemId, entry.Kcal, entry.Grams).Should().Be(((int?)null, 67m, 50m));
    }

    [Fact]
    public async Task Missing_portion_weights_are_filled_by_name_or_barcode_and_ones_set_by_hand_stay()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var (barcode, kept) = ("38" + Random.Shared.NextInt64(10_000_000_000, 99_999_999_999), "38" + Random.Shared.NextInt64(10_000_000_000, 99_999_999_999));
        var userId = await fixture.CreateUserAsync();
        await using (var db = fixture.CreateContext(null))
        {
            db.FoodItems.AddRange(
                new FoodItem { Name = $"Bananas, raw {tag}", Source = FoodSource.Usda, KcalPer100g = 89, ProteinPer100g = 1, CarbsPer100g = 23, FatPer100g = 0.3m },
                new FoodItem { Name = $"Pancake {tag}", NameBg = $"Палачинка {tag}", Source = FoodSource.Reference, KcalPer100g = 220, ProteinPer100g = 6, CarbsPer100g = 30, FatPer100g = 8 },
                new FoodItem { Name = $"Pancake {tag}", NameBg = $"Палачинка {tag}", Source = FoodSource.Manual, OwnerUserId = userId, KcalPer100g = 200, ProteinPer100g = 6, CarbsPer100g = 30, FatPer100g = 6 },
                new FoodItem { Name = "Кроасан", NameBg = "Кроасан", Barcode = barcode, Source = FoodSource.OpenFoodFacts, KcalPer100g = 450, ProteinPer100g = 6, CarbsPer100g = 50, FatPer100g = 25 },
                new FoodItem { Name = "Кроасан", NameBg = "Кроасан", Barcode = kept, Source = FoodSource.OpenFoodFacts, KcalPer100g = 450, ProteinPer100g = 6, CarbsPer100g = 50, FatPer100g = 25, PieceGrams = 60 });
            await db.SaveChangesAsync();
        }

        var weights = TempCsv("match,key,piece_g,serving_g,source", $"usda,\"Bananas, raw {tag}\",118,,USDA", $"reference,Палачинка {tag},50,100,Menu", $"barcode,{barcode},92,,OFF", $"barcode,{kept},92,,OFF");
        await using (var db = fixture.CreateContext(null))
        {
            (await DataFixups.RunAsync(db, default, portionWeights: weights)).PortionWeights.Should().Be(3);
            (await DataFixups.RunAsync(db, default, portionWeights: weights)).PortionWeights.Should().Be(0, "a second start finds nothing to change");
        }

        await using var check = fixture.CreateContext(null);
        async Task<(decimal?, decimal?)> WeightsAsync(System.Linq.Expressions.Expression<Func<FoodItem, bool>> food) =>
            await check.FoodItems.IgnoreQueryFilters().SingleAsync(food) is var f ? (f.PieceGrams, f.DefaultServingGrams) : default;
        (await WeightsAsync(f => f.Name == $"Bananas, raw {tag}")).Should().Be((118m, null));
        (await WeightsAsync(f => f.NameBg == $"Палачинка {tag}" && f.Source == FoodSource.Reference)).Should().Be((50m, 100m));
        (await WeightsAsync(f => f.OwnerUserId == userId)).Should().Be(((decimal?)null, (decimal?)null), "an account's own food isn't touched");
        (await WeightsAsync(f => f.Barcode == barcode)).Should().Be((92m, null));
        (await WeightsAsync(f => f.Barcode == kept)).Should().Be((60m, null), "a weight already set stays");
    }

    [Fact]
    public void Every_portion_weight_names_one_seeded_food_and_its_source()
    {
        var usda = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Data", "Seed", "usda-foods.csv"));
        var bg = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Data", "Seed", "bg-foods.csv"));
        var rows = File.ReadLines(DataFixups.PortionWeightsPath).Skip(1).Where(l => l.Length > 0).Select(UsdaSeed.ParseCsvLine).ToList();
        rows.Select(f => (f[0], f[1])).Should().OnlyHaveUniqueItems();
        foreach (var f in rows)
        {
            var row = string.Join(",", f);
            // Reference foods come from the dishes file, which isn't in the repository, so their names can't be checked here.
            (f[0] switch
            {
                "usda" => usda.Contains($"\"{f[1]}\"") || usda.Contains("," + f[1] + ","),
                "barcode" => bg.Contains("," + f[1] + ","),
                _ => f[0] == "reference",
            }).Should().BeTrue(row);
            var weights = f[2..4].Where(w => w.Length > 0).Select(w => decimal.Parse(w, System.Globalization.CultureInfo.InvariantCulture)).ToList();
            weights.Should().NotBeEmpty(row).And.OnlyContain(w => w >= 5 && w <= 500, row);
            f[4].Should().NotBeNullOrWhiteSpace(row);
        }
    }

    [Fact]
    public void The_retired_products_are_not_in_the_seed()
    {
        var seed = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Data", "Seed", "bg-foods.csv"));
        foreach (var line in File.ReadLines(DataFixups.RetiredProductsPath).Skip(1))
        {
            seed.Should().NotContain("product," + line.Split(',')[0] + ",");
        }
    }

    [Fact]
    public async Task Seeded_products_still_at_their_old_names_are_corrected_and_others_stay()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var (matching, changedSince) = ("38" + Random.Shared.NextInt64(10_000_000_000, 99_999_999_999), "38" + Random.Shared.NextInt64(10_000_000_000, 99_999_999_999));
        var userId = await fixture.CreateUserAsync();
        await using (var db = fixture.CreateContext(null))
        {
            var oldItem = new FoodItem { Name = $"Alaska fillet {tag}", NameBg = $"Филе от аляска {tag}", Barcode = matching, Source = FoodSource.OpenFoodFacts, KcalPer100g = 80 };
            var editedItem = new FoodItem { Name = $"Refreshed name {tag}", NameBg = $"Филе от аляска {tag}", Barcode = changedSince, Source = FoodSource.OpenFoodFacts, KcalPer100g = 80 };
            var privateItem = new FoodItem { Name = $"Alaska fillet {tag}", NameBg = $"Филе от аляска {tag}", Barcode = matching, Source = FoodSource.Manual, OwnerUserId = userId, AddedByUserId = userId, KcalPer100g = 80 };
            db.FoodItems.AddRange(oldItem, editedItem, privateItem);
            await db.SaveChangesAsync();
            db.FoodShortNames.AddRange(
                new FoodShortName { FoodItemId = oldItem.Id, Language = "bg", SourceName = oldItem.NameBg!, ShortName = "Филе от аляска" },
                new FoodShortName { FoodItemId = editedItem.Id, Language = "bg", SourceName = editedItem.NameBg!, ShortName = "Обновено филе" });
            await db.SaveChangesAsync();
        }

        var fixes = TempCsv(
            "barcode,old_name_bg,name_bg,old_name_en,name_en",
            $"{matching},Филе от аляска {tag},Филе от аляски минтай {tag},Alaska fillet {tag},Alaska pollock fillet {tag}",
            $"{changedSince},Филе от аляска {tag},Филе от аляски минтай {tag},Alaska fillet {tag},Alaska pollock fillet {tag}");
        await using (var db = fixture.CreateContext(null))
        {
            (await DataFixups.RunAsync(db, default, productNameFixes: fixes)).ProductNames.Should().Be(1);
            (await DataFixups.RunAsync(db, default, productNameFixes: fixes)).ProductNames.Should().Be(0, "a second start finds nothing to change");
        }

        await using var check = fixture.CreateContext(null);
        var updated = await check.FoodItems.IgnoreQueryFilters().SingleAsync(f => f.OwnerUserId == null && f.Barcode == matching);
        (updated.NameBg, updated.Name).Should().Be(($"Филе от аляски минтай {tag}", $"Alaska pollock fillet {tag}"));
        (await check.FoodShortNames.AnyAsync(s => s.FoodItemId == updated.Id)).Should().BeFalse("stale short name is cleared when renamed");
        var kept = await check.FoodItems.IgnoreQueryFilters().SingleAsync(f => f.OwnerUserId == null && f.Barcode == changedSince);
        kept.Name.Should().Be($"Refreshed name {tag}", "a product changed since keeps its names");
        (await check.FoodShortNames.AnyAsync(s => s.FoodItemId == kept.Id)).Should().BeTrue();
        var own = await check.FoodItems.IgnoreQueryFilters().SingleAsync(f => f.OwnerUserId == userId && f.Barcode == matching);
        own.NameBg.Should().Be($"Филе от аляска {tag}", "a private food isn't touched");
    }

    [Fact]
    public void Every_product_name_fix_matches_its_seed_row()
    {
        var seed = File.ReadLines(BgFoodSeed.DefaultPath).Skip(1).Select(UsdaSeed.ParseCsvLine)
            .Where(f => f.Count > 3 && f[0] == "product")
            .ToDictionary(f => f[1], f => (Bg: f[2], En: f[3]), StringComparer.Ordinal);
        var rows = File.ReadLines(DataFixups.ProductNameFixesPath).Skip(1).Where(l => l.Length > 0).Select(UsdaSeed.ParseCsvLine).ToList();
        rows.Select(f => f[0]).Should().OnlyHaveUniqueItems();
        foreach (var f in rows)
        {
            seed.Should().ContainKey(f[0]);
            seed[f[0]].Should().Be((f[2], f[4]), f[0]);
        }
    }

    [Fact]
    public async Task USDA_foods_seeded_earlier_get_their_Bulgarian_names_once()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        await using (var db = fixture.CreateContext(null))
        {
            db.FoodItems.Add(new FoodItem { Name = $"Bananas, raw {tag}", Source = FoodSource.Usda, KcalPer100g = 89 });
            db.FoodItems.Add(new FoodItem { Name = $"Apples, raw {tag}", NameBg = "Already named", Source = FoodSource.Usda, KcalPer100g = 52 });
            await db.SaveChangesAsync();
        }

        var csv = TempCsv(
            "fdc_id,name,kcal,protein,carbs,fat,name_bg",
            $"1,\"Bananas, raw {tag}\",89.0,1.1,22.8,0.3,\"Банан, суров\"",
            $"2,\"Apples, raw {tag}\",52.0,0.3,13.8,0.2,\"Ябълка, сурова\"");
        await using (var db = fixture.CreateContext(null))
        {
            await UsdaSeed.SeedAsync(db, csv, default);
        }

        await using var check = fixture.CreateContext(null);
        (await check.FoodItems.IgnoreQueryFilters().SingleAsync(f => f.Name == $"Bananas, raw {tag}")).NameBg.Should().Be("Банан, суров");
        (await check.FoodItems.IgnoreQueryFilters().SingleAsync(f => f.Name == $"Apples, raw {tag}")).NameBg.Should().Be("Already named");
    }
}

/// <summary>Checks the seed files that ship with the app, so a broken data pipeline run fails the build.</summary>
public class ShippedSeedFileTests
{
    public static TheoryData<string, int> Files => new()
    {
        { UsdaSeed.DefaultPath, 2 },
        { BgFoodSeed.DefaultPath, 5 },
    };

    [Theory]
    [MemberData(nameof(Files))]
    public void Every_row_has_a_name_and_numeric_macros(string path, int firstMacroColumn)
    {
        var bad = File.ReadLines(path).Skip(1)
            .Select(UsdaSeed.ParseCsvLine)
            .Where(f => f.Count <= firstMacroColumn + 3
                || f.Skip(firstMacroColumn).Take(4).Any(v => !decimal.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) || d < 0))
            .Select(f => string.Join(",", f))
            .Take(5)
            .ToList();

        bad.Should().BeEmpty();
        File.ReadLines(path).Skip(1).Should().NotBeEmpty();
    }

    // A Latin letter inside a Cyrillic word or the reverse (or a garbled word like "буrelation") in any food name.
    [Theory]
    [MemberData(nameof(Files))]
    public void No_food_name_mixes_Latin_and_Cyrillic_letters(string path, int firstMacroColumn)
    {
        File.ReadLines(path).Skip(1)
            .Select(UsdaSeed.ParseCsvLine)
            .SelectMany(f => f.Take(firstMacroColumn).Concat(f.Skip(firstMacroColumn + 4).Where(v => !decimal.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _))))
            .Where(Plate.Core.Text.MixedScript.HasMixedWord)
            .Should().BeEmpty();
    }
}
