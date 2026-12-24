using System.Globalization;
using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Plate.Core.Domain;
using Plate.Core.Training;
using Plate.Web.Data;
using Plate.Web.Data.Seed;
using Plate.Web.Features;
using Plate.Web.Features.Admin;
using Plate.Web.Features.Food;
using Plate.Web.Features.Localization;
using Plate.Web.Features.Training;

namespace Plate.Web.Tests;

/// <summary>The administrator's screens for the exercises and foods everyone has (SPEC 14.14).</summary>
public class SharedCatalogueTests(PostgresFixture fixture) : IDisposable, IClassFixture<PostgresFixture>
{
    private readonly AppFactory app = new(fixture);

    public void Dispose() => app.Dispose();

    private static AdminAuditLog Audit(AppDbContext db) => new(db, new HttpContextAccessor(), TimeProvider.System);
    private static SharedExercises Exercises(AppDbContext db) => new(db, Audit(db), TimeProvider.System);
    private static SharedFoods Foods(AppDbContext db) => new(db, Audit(db), TimeProvider.System);

    private static T In<T>(string culture, Func<T> read)
    {
        var before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            return read();
        }
        finally
        {
            CultureInfo.CurrentUICulture = before;
        }
    }

    private static string Tag() => Guid.NewGuid().ToString("N")[..8];

    private static SharedExerciseInput Exercise(string name, string nameBg, ExerciseCategory category = ExerciseCategory.Strength, decimal? met = null) =>
        new(name, nameBg, "Описание", Muscle.Back, Equipment.Machine, [Muscle.Back, Muscle.Biceps], new ExerciseInfo(category, "Description", null, met));

    private static SharedFoodInput Food(string name, string? nameBg = null, string? barcode = null, decimal kcal = 100) =>
        new(name, nameBg, null, barcode, FoodCategory.Dishes, FoodUnit.Grams, kcal, 10, 5, 2, null, null, 200, null, null, false);

    [Fact]
    public async Task A_new_shared_exercise_is_for_everyone_in_both_languages()
    {
        var tag = Tag();
        await using (var db = fixture.CreateContext(null))
        {
            await Exercises(db).AddAsync(Exercise($"Row {tag}", $"Гребане {tag}", ExerciseCategory.Cardio, 7.3m), default);
        }

        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var exercise = (await s.Exercises.ListAsync(default)).Single(e => e.Name == $"Row {tag}");
        exercise.Should().BeEquivalentTo(new { OwnerUserId = (string?)null, SeedName = (string?)null, Met = 7.3m, SecondaryMuscles = new[] { Muscle.Biceps } });

        var localizer = new Localizer(new Dictionary<string, string>());
        In("en", () => (localizer.Exercise(exercise), localizer.Description(exercise))).Should().Be(($"Row {tag}", "Description"));
        In("bg", () => (localizer.Exercise(exercise), localizer.Description(exercise))).Should().Be(($"Гребане {tag}", "Описание"));

        var own = () => s.Exercises.UpdateAsync(exercise.Id, "Mine", Muscle.Back, Equipment.Machine, [], default);
        await own.Should().ThrowAsync<NotFoundException>("only the admin area changes the library");
        await using var again = fixture.CreateContext(null);
        var twice = () => Exercises(again).AddAsync(Exercise($"row {tag}", "Друго"), default);
        await twice.Should().ThrowAsync<ValidationException>().WithMessage("There is already an exercise*");
    }

    [Fact]
    public async Task A_renamed_library_exercise_survives_a_start_and_stays_in_the_starter_plans()
    {
        var connection = await fixture.NewDatabaseAsync($"rename_{Tag()}");
        var plan = StarterPlans.All[0];
        var seedName = plan.Templates[0].Exercises[0].ExerciseName;
        int id, count;
        await using (var db = fixture.CreateContext(null, connection))
        {
            await db.Database.MigrateAsync();
            await ExerciseCatalogue.SeedAsync(db, default);
            count = await db.Exercises.CountAsync();
            var exercise = await db.Exercises.SingleAsync(e => e.Name == seedName);
            id = exercise.Id;
            await Exercises(db).UpdateAsync(id, new SharedExerciseInput("Renamed", "Преименувано", null, exercise.PrimaryMuscle, exercise.Equipment, [], new ExerciseInfo()), default);
            await Exercises(db).ArchiveAsync(id, true, default);
            await Exercises(db).AddAsync(Exercise(seedName, "Друго упражнение"), default); // its first name is free again
            count++;
        }

        await using (var db = fixture.CreateContext(null, connection))
        {
            await ExerciseCatalogue.SeedAsync(db, default);
            (await db.Exercises.CountAsync()).Should().Be(count, "the renamed one isn't missing");
            (await db.Exercises.SingleAsync(e => e.Id == id)).Should().BeEquivalentTo(new { Name = "Renamed", NameBg = "Преименувано", SeedName = seedName, Description = (string?)null, IsArchived = true },
                "what the administrator cleared isn't filled in again");
            db.Users.Add(new AppUser { Id = "u1", UserName = "u1" });
            await db.SaveChangesAsync();
        }

        await using var mine = fixture.CreateContext("u1", connection);
        var templates = await new TemplateService(mine, new FixedCurrentUser("u1"), TimeProvider.System).CreateFromStarterPlanAsync(plan.Id, name => name, default);
        templates[0].Exercises[0].ExerciseId.Should().Be(id);
    }

    [Fact]
    public async Task An_exercise_someone_uses_keeps_its_kind_and_is_only_archived()
    {
        var tag = Tag();
        await using var db = fixture.CreateContext(null);
        var exercises = Exercises(db);
        var used = await exercises.AddAsync(Exercise($"Used {tag}", $"Ползвано {tag}"), default);
        var unused = await exercises.AddAsync(Exercise($"Unused {tag}", $"Неползвано {tag}"), default);
        await using (var s = new UserScope(fixture, await fixture.CreateUserAsync()))
        {
            await s.Templates.AddExerciseAsync((await s.Templates.CreateAsync("A", default)).Id, used.Id, default);
        }

        await exercises.Invoking(e => e.DeleteAsync(used.Id, default)).Should().ThrowAsync<ValidationException>().WithMessage("*Archive it instead.");
        await exercises.Invoking(e => e.UpdateAsync(used.Id, Exercise(used.Name, used.NameBg!, ExerciseCategory.Stretching), default)).Should().ThrowAsync<ValidationException>();
        await exercises.DeleteAsync(unused.Id, default);
        var library = await db.Exercises.FirstAsync(e => e.SeedName != null);
        await exercises.Invoking(e => e.DeleteAsync(library.Id, default)).Should().ThrowAsync<ValidationException>().WithMessage("*comes with the app*");

        await exercises.ArchiveAsync(used.Id, true, default);
        await using var other = new UserScope(fixture, await fixture.CreateUserAsync());
        (await other.Exercises.ListAsync(default)).Should().NotContain(e => e.Id == used.Id).And.NotContain(e => e.Id == unused.Id);
        await exercises.ArchiveAsync(used.Id, false, default);
        (await other.Exercises.ListAsync(default)).Should().Contain(e => e.Id == used.Id);
        (await db.AdminAudit.Where(a => a.Target == used.Name).OrderBy(a => a.Id).Select(a => a.Action).ToListAsync())
            .Should().Equal(AuditActions.ExerciseCreate, AuditActions.ExerciseArchive, AuditActions.ExerciseRestore);
    }

    [Fact]
    public async Task The_list_of_foods_is_searched_filtered_sorted_and_paged_without_anyones_own_foods()
    {
        var tag = Tag();
        var userId = await fixture.CreateUserAsync();
        await using var db = fixture.CreateContext(userId);
        for (var i = 1; i <= SharedFoods.PageSize + 1; i++)
        {
            db.FoodItems.Add(new FoodItem { Name = $"Soup {tag} {i:00}", NameBg = $"Супа {tag} {i:00}", Brand = i == 7 ? "50%_brand" : null, Source = i == 7 ? FoodSource.OpenFoodFacts : FoodSource.Reference, KcalPer100g = i, Category = FoodCategory.Dishes });
        }

        db.FoodItems.Add(new FoodItem { Name = $"Soup {tag} mine", OwnerUserId = userId, Source = FoodSource.Manual });
        await db.SaveChangesAsync();
        var foods = Foods(db);

        var first = await foods.ListAsync(new FoodQuery($"{tag} soup"), 1, default);
        (first.Total, first.Pages, first.Items.Count).Should().Be((SharedFoods.PageSize + 1, 2, SharedFoods.PageSize));
        first.Items[0].Name.Should().Be($"Soup {tag} 01");
        var last = await foods.ListAsync(new FoodQuery($"супа {tag}"), 99, default);
        (last.Number, last.Items.Single().Name).Should().Be((2, $"Soup {tag} {SharedFoods.PageSize + 1}"), "a page past the end is the last one");

        (await foods.ListAsync(new FoodQuery(tag, Sort: FoodSort.MostEnergy), 1, default)).Items[0].KcalPer100g.Should().Be(SharedFoods.PageSize + 1);
        (await foods.ListAsync(new FoodQuery(tag, Source: FoodSource.OpenFoodFacts), 1, default)).Total.Should().Be(1);
        (await foods.ListAsync(new FoodQuery(tag, FoodCategory.Fruit), 1, default)).Total.Should().Be(0);
        (await foods.ListAsync(new FoodQuery($"{tag} 0%_br"), 1, default)).Total.Should().Be(1, "% and _ are what they look like");
        (await foods.ListAsync(new FoodQuery($"{tag} 1%2"), 1, default)).Total.Should().Be(0);

        var mine = await db.FoodItems.SingleAsync(f => f.OwnerUserId == userId);
        await foods.Invoking(f => f.GetAsync(mine.Id, default)).Should().ThrowAsync<NotFoundException>("even the administrator's own food isn't a shared one");
    }

    [Fact]
    public async Task A_shared_food_that_is_renamed_or_deleted_leaves_the_past_alone_and_the_seed_does_not_bring_it_back()
    {
        var tag = Tag();
        var barcode = "3800000" + Random.Shared.Next(100_000, 999_999);
        barcode = barcode[..12] + CheckDigit(barcode[..12]);
        var csv = Path.Combine(Path.GetTempPath(), $"foods-{tag}.csv");
        await File.WriteAllLinesAsync(csv,
        [
            "kind,barcode,name_bg,name_en,brand,kcal,protein,carbs,fat,serving_g,source,fiber,satfat,piece_g,basis,category",
            $"generic,,\"Леща {tag}, сурова\",\"Lentils {tag}, raw\",,350,24,60,1,,https://example.test,,,30,estimate,Legumes",
            $"product,{barcode},Вафла {tag},,Марка,500,5,60,25,30,https://example.test,,,,,SweetsAndSnacks",
        ]);
        var userId = await fixture.CreateUserAsync();
        await using var db = fixture.CreateContext(null);
        await BgFoodSeed.SeedAsync(db, csv, default);
        var lentils = await db.FoodItems.SingleAsync(f => f.NameBg == $"Леща {tag}, сурова");
        var wafer = await db.FoodItems.SingleAsync(f => f.Barcode == barcode);
        FoodLogEntry Entry(FoodItem food) => new() { UserId = userId, Date = new DateOnly(2027, 1, 5), Meal = Meal.Lunch, Description = food.Name, Grams = 100, Kcal = 350, FoodItemId = food.Id, Source = EntrySource.Search };
        db.FoodLog.AddRange(Entry(lentils), Entry(wafer));
        await db.SaveChangesAsync();

        await Foods(db).UpdateAsync(lentils.Id, Food($"Lentils {tag}", $"Леща {tag}", kcal: 340), default);
        await Foods(db).DeleteAsync(wafer.Id, default);
        db.ChangeTracker.Clear();
        await BgFoodSeed.SeedAsync(db, csv, default);
        File.Delete(csv);

        var left = await db.FoodItems.Where(f => f.Name.Contains(tag) || f.NameBg!.Contains(tag)).ToListAsync();
        left.Should().ContainSingle().Which.Should().BeEquivalentTo(new { NameBg = $"Леща {tag}", KcalPer100g = 340m, PieceGrams = (decimal?)null, ValuesEstimated = false, OwnerUserId = (string?)null },
            "the start fills in nothing the administrator left empty");
        await using var mine = fixture.CreateContext(userId);
        var log = await mine.FoodLog.OrderBy(e => e.Id).ToListAsync();
        log.Select(e => (e.Description, e.Kcal, e.Status)).Should().Equal(($"Lentils {tag}, raw", 350m, "raw"), ($"Вафла {tag}", 350m, null));
        log.Select(e => e.FoodItemId).Should().Equal(lentils.Id, null);
    }

    private static int CheckDigit(string twelve) =>
        (10 - twelve.Select((c, i) => (c - '0') * (i % 2 == 0 ? 1 : 3)).Sum() % 10) % 10;

    [Fact]
    public async Task Two_shared_foods_cannot_have_one_barcode()
    {
        const string barcode = "4006381333931";
        await using var db = fixture.CreateContext(null);
        var first = await Foods(db).AddAsync(Food("First", barcode: barcode), default);
        first.Should().BeEquivalentTo(new { OwnerUserId = (string?)null, AddedByUserId = (string?)null, Source = FoodSource.Manual });

        await using var other = fixture.CreateContext(null);
        await Foods(other).Invoking(f => f.AddAsync(Food("Second", barcode: barcode), default)).Should().ThrowAsync<ValidationException>().WithMessage("Another shared food*");
        await using var third = fixture.CreateContext(null);
        await Foods(third).Invoking(f => f.AddAsync(Food("Third") with { PieceGrams = 0 }, default)).Should().ThrowAsync<ValidationException>();
    }

    [Fact]
    public async Task An_administrator_adds_and_changes_both_from_the_admin_area_and_nobody_else_can()
    {
        var tag = Tag();
        var admin = await AdminTests.UnlockedDevAsync(app);
        var token = await AppFactory.TokenAsync(admin, "/admin/exercises/new");
        var form = new Dictionary<string, string>
        {
            ["name"] = $"Press {tag}", ["nameBg"] = $"Преса {tag}", ["primaryMuscle"] = "Chest", ["equipment"] = "Machine", ["category"] = "Strength",
        };
        AppFactory.IsRedirectTo(await AppFactory.PostAsync(admin, "/admin/exercises", token, form), "/admin/exercises").Should().BeTrue();
        WebUtility.HtmlDecode(await admin.GetStringAsync("/admin/exercises")).Should().Contain($"Press {tag}").And.Contain("Exercise saved.");

        var food = new Dictionary<string, string>
        {
            ["name"] = $"Stew {tag}", ["unit"] = "Grams", ["kcal"] = "120.5", ["protein"] = "9", ["carbs"] = "8", ["fat"] = "5,5",
        };
        food["pieceGrams"] = "0.04"; // would be stored as 0, which can't be saved again
        await AppFactory.PostAsync(admin, "/admin/foods", token, food);
        (await admin.GetStringAsync($"/admin/foods?q={tag}")).Should().NotContain($"Stew {tag}");
        food.Remove("pieceGrams");
        AppFactory.IsRedirectTo(await AppFactory.PostAsync(admin, "/admin/foods", token, food), "/admin/foods").Should().BeTrue();
        WebUtility.HtmlDecode(await admin.GetStringAsync($"/admin/foods?q={tag}")).Should().Contain($"Stew {tag}").And.Contain("1 food");

        await using var db = fixture.CreateContext(null);
        var saved = await db.FoodItems.SingleAsync(f => f.Name == $"Stew {tag}");
        saved.FatPer100g.Should().Be(5.5m);
        WebUtility.HtmlDecode(await admin.GetStringAsync($"/admin/foods/{saved.Id}")).Should().Contain("value=\"120.5\"").And.Contain("Delete food");
        var library = await db.Exercises.FirstAsync(e => e.SeedName == "Bench press");
        WebUtility.HtmlDecode(await admin.GetStringAsync($"/admin/exercises/{library.Id}")).Should().Contain("value=\"Лежанка\"", "the app's translation is there to be changed")
            .And.Contain("Archive exercise").And.NotContain("Delete exercise");

        var (email, password) = await app.CreateUserAsync();
        var user = app.NewClient();
        await AppFactory.LoginAsync(user, email, password);
        foreach (var path in new[] { "/admin/exercises", $"/admin/exercises/{library.Id}", "/admin/foods", $"/admin/foods/{saved.Id}" })
        {
            (await user.GetAsync(path)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        }

        var userToken = await AppFactory.TokenAsync(user, "/settings");
        (await AppFactory.PostAsync(user, $"/admin/foods/{saved.Id}/delete", userToken)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await AppFactory.PostAsync(user, $"/admin/exercises/{library.Id}/archive", userToken, new() { ["archived"] = "true" })).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
