using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Core.Time;
using Plate.Web.Data;
using Plate.Web.Features;
using Plate.Web.Features.Food;
using Plate.Web.Features.Undo;

namespace Plate.Web.Tests;

/// <summary>Your foods in Settings (SPEC 7, Your foods): the rules in the service, then the pages.</summary>
public class OwnFoodTests(AppFixture host) : IClassFixture<AppFixture>
{
    private readonly PostgresFixture fixture = host.Db;
    private readonly AppFactory app = host.App;

    private static DateOnly Today => UserClock.Today(DateTimeOffset.UtcNow, UserProfile.DefaultTimeZoneId);

    private async Task<UserScope> UserAsync() => new(fixture, await fixture.CreateUserAsync());

    private static OwnFoodInput Lentils => new("Леща на мама", null, FoodCategory.Dishes, FoodUnit.Grams, 95, 6, 12, 2.5m, 0.4m, 4, 350);

    [Fact]
    public async Task A_food_is_added_without_logging_it_then_changed_and_deleted()
    {
        await using var s = await UserAsync();
        var food = await s.OwnFoods.AddAsync(Lentils, default);
        (await s.Db.FoodLog.CountAsync()).Should().Be(0);

        await s.OwnFoods.UpdateAsync(food.Id, new OwnFoodInput(" Айран ", "3800 0654 02026", FoodCategory.Drinks, FoodUnit.Millilitres, 38.5m, 1.9m, 2.8m, 2, null, null, null), default);

        await using (var db = fixture.CreateContext(s.UserId))
        {
            var saved = (await db.FoodItems.Where(f => f.OwnerUserId == s.UserId).ToListAsync()).Should().ContainSingle().Subject;
            OwnFoodInput.From(saved).Should().Be(new OwnFoodInput("Айран", "3800065402026", FoodCategory.Drinks, FoodUnit.Millilitres, 38.5m, 1.9m, 2.8m, 2, null, null, null));
            saved.Source.Should().Be(FoodSource.Manual);
        }

        await s.OwnFoods.DeleteAsync(food.Id, default);
        (await s.OwnFoods.ListAsync(default)).Should().BeEmpty();
        await s.Invoking(x => x.OwnFoods.DeleteAsync(food.Id, default)).Should().ThrowAsync<NotFoundException>();
    }

    [Fact]
    public async Task What_is_logged_and_saved_stays_as_it_was_after_a_change_and_after_deleting()
    {
        await using var s = await UserAsync();
        var food = await s.OwnFoods.AddAsync(Lentils, default);
        await s.FoodLog.AddAsync([new NewEntry(Today.AddDays(-3), Meal.Lunch, food.Name, 200, food.Per100(), food.Id, EntrySource.Search)], default);
        await s.SavedMeals.SaveFromMealAsync(Today.AddDays(-3), Meal.Lunch, "Обяд", default);
        async Task<(string, decimal, FoodUnit, decimal, decimal, string, decimal, decimal)> KeptAsync()
        {
            await using var db = fixture.CreateContext(s.UserId);
            var e = await db.FoodLog.SingleAsync();
            var m = await db.Set<SavedMealItem>().SingleAsync();
            return (e.Description, e.Grams, e.Unit, e.Kcal, e.ProteinG, m.Description, m.Grams, m.Kcal);
        }

        var before = await KeptAsync();
        before.Should().Be(("Леща на мама", 200m, FoodUnit.Grams, 190m, 12m, "Леща на мама", 200m, 190m));

        await s.OwnFoods.UpdateAsync(food.Id, Lentils with { Name = "Друго", Kcal = 300, Unit = FoodUnit.Millilitres }, default);
        (await KeptAsync()).Should().Be(before);

        await s.OwnFoods.DeleteAsync(food.Id, default);
        (await KeptAsync()).Should().Be(before);
        (await fixture.CreateContext(s.UserId).FoodLog.SingleAsync()).FoodItemId.Should().BeNull();
    }

    [Fact]
    public async Task Only_the_accounts_own_foods_typed_in_by_hand_can_be_reached()
    {
        await using var s = await UserAsync();
        await using var other = await UserAsync();
        var theirs = await other.OwnFoods.AddAsync(Lentils, default);
        var shared = await other.Foods.CreateManualAsync("Споделена", "3800065402033", new Per100g(50, 1, 10, 0), null, share: true, default);
        var recipe = new FoodItem { Name = "Супа", OwnerUserId = s.UserId, Source = FoodSource.Recipe, KcalPer100g = 40 };
        s.Db.FoodItems.Add(recipe);
        await s.Db.SaveChangesAsync();

        (await s.OwnFoods.ListAsync(default)).Should().BeEmpty();
        foreach (var id in new[] { theirs.Id, shared.Id, recipe.Id })
        {
            await s.Invoking(x => x.OwnFoods.GetAsync(id, default)).Should().ThrowAsync<NotFoundException>();
            await s.Invoking(x => x.OwnFoods.UpdateAsync(id, Lentils, default)).Should().ThrowAsync<NotFoundException>();
            await s.Invoking(x => x.OwnFoods.DeleteAsync(id, default)).Should().ThrowAsync<NotFoundException>();
        }
    }

    public static TheoryData<OwnFoodInput, string> Refused => new()
    {
        { Lentils with { Name = "  " }, "Name must be 1 to 200 characters." },
        { Lentils with { Kcal = null }, "Enter the energy, protein, carbs and fat." },
        { Lentils with { Fat = null }, "Enter the energy, protein, carbs and fat." },
        { Lentils with { Kcal = 901 }, "Values per 100 g are impossible*" },
        { Lentils with { SaturatedFat = 5 }, "Fiber can't be over 100 g*" },
        { Lentils with { ServingGrams = 0 }, "The amount must be between 0.1 and 3000." },
        { Lentils with { Barcode = "3800065402021" }, "That isn't a valid EAN or UPC barcode." },
        { Lentils with { Barcode = "3800065402040" }, "You already have a food with that barcode." },
        { Lentils with { Category = (FoodCategory)99 }, "This food form is out of date*" },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task A_wrong_value_is_refused_for_a_new_food_and_for_a_change(OwnFoodInput input, string error)
    {
        await using var s = await UserAsync();
        await s.OwnFoods.AddAsync(Lentils with { Name = "Първа", Barcode = "3800065402040" }, default);
        var food = await s.OwnFoods.AddAsync(Lentils, default);

        await s.Invoking(x => x.OwnFoods.AddAsync(input, default)).Should().ThrowAsync<ValidationException>().WithMessage(error);
        await s.Invoking(x => x.OwnFoods.UpdateAsync(food.Id, input, default)).Should().ThrowAsync<ValidationException>().WithMessage(error);

        await using var fresh = new UserScope(fixture, s.UserId);
        (await fresh.OwnFoods.ListAsync(default)).Should().HaveCount(2);
        OwnFoodInput.From(await fresh.OwnFoods.GetAsync(food.Id, default)).Should().Be(Lentils);
    }

    [Fact]
    public async Task The_pages_add_show_change_and_delete_a_food()
    {
        var (client, _) = await app.SignedInClientAsync();
        var token = await AppFactory.TokenAsync(client, "/settings/foods/new");
        async Task<string> PageAsync(string path) => WebUtility.HtmlDecode(await client.GetStringAsync(path));
        Task<HttpResponseMessage> PostAsync(string path, string kcal, string category = "Dishes") => AppFactory.PostAsync(client, path, token, new()
        {
            ["name"] = "Мусака", ["barcode"] = "", ["category"] = category, ["unit"] = "Grams",
            ["kcal"] = kcal, ["protein"] = "7,5", ["carbs"] = "9", ["fat"] = "8", ["saturatedFat"] = "", ["fiber"] = "", ["servingGrams"] = "300",
        });

        (await PageAsync("/settings")).Should().Contain("href=\"/settings/foods\"");
        (await PageAsync("/settings/foods")).Should().Contain("No foods of your own yet");

        AppFactory.IsRedirectTo(await PostAsync("/settings/foods", "140,5"), "/settings/foods").Should().BeTrue();
        var list = await PageAsync("/settings/foods");
        list.Should().Contain("Food saved.").And.Contain("Мусака").And.Contain("Dishes · Per 100 g").And.Contain("140 kcal");
        var food = Regex.Match(list, "href=\"(/settings/foods/\\d+)\"").Groups[1].Value;
        (await PageAsync(food)).Should().Contain("value=\"140.5\"").And.Contain("value=\"7.5\"").And.Contain("<option value=\"Dishes\" selected");

        (await PostAsync(food, "")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await PostAsync(food, "150", "Gravel")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        AppFactory.IsRedirectTo(await PostAsync(food, "150"), "/settings/foods").Should().BeTrue();
        (await PageAsync("/settings/foods")).Should().Contain("150 kcal");

        AppFactory.IsRedirectTo(await AppFactory.PostAsync(client, $"{food}/delete", token), "/settings/foods").Should().BeTrue();
        (await PageAsync("/settings/foods")).Should().Contain("Food deleted.").And.Contain("No foods of your own yet");
        (await client.GetAsync(food)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Recent_and_the_typed_suggestions_offer_a_changed_food_with_its_new_values()
    {
        await using var s = await UserAsync();
        var food = await s.OwnFoods.AddAsync(Lentils, default);
        await s.FoodLog.AddAsync([new NewEntry(Today, Meal.Lunch, food.Name, 200, food.Per100(), food.Id, EntrySource.Search)], default);

        await s.OwnFoods.UpdateAsync(food.Id, Lentils with { Kcal = 300, Unit = FoodUnit.Millilitres }, default);

        var recent = (await s.FoodLog.RecentsAsync(Today, Meal.Lunch, default)).Should().ContainSingle().Subject;
        (recent.Per100.Kcal, recent.Unit, recent.LastGrams).Should().Be((300m, FoodUnit.Millilitres, 200m));
        (await s.FoodLog.TypedSuggestionsAsync("Леща на мама", Today, Meal.Lunch, default)).Should().ContainSingle().Which.Per100.Kcal.Should().Be(300);
    }

    [Theory]
    [InlineData("Chicken raw", "Chicken cooked", "raw")]
    [InlineData("Chicken raw", null, "raw")]
    [InlineData("Chicken raw", "Chicken raw, free range", "raw")]
    [InlineData("Chicken", "Chicken cooked", null)]
    public async Task A_past_day_keeps_its_raw_or_cooked_label_when_the_food_is_renamed_or_deleted(string name, string? newName, string? label)
    {
        await using var s = await UserAsync();
        var food = await s.OwnFoods.AddAsync(Lentils with { Name = name }, default);
        await s.FoodLog.AddAsync([new NewEntry(Today.AddDays(-3), Meal.Lunch, food.Name, 200, food.Per100(), food.Id, EntrySource.Search)], default);
        using var scope = app.Services.CreateScope();
        var localizer = scope.ServiceProvider.GetRequiredService<Plate.Web.Features.Localization.Localizer>();
        async Task<string?> LabelAsync()
        {
            await using var db = fixture.CreateContext(s.UserId);
            return localizer.Status(await db.FoodLog.Include(e => e.FoodItem).SingleAsync());
        }

        (await LabelAsync()).Should().Be(label);
        if (newName is null)
        {
            await s.OwnFoods.DeleteAsync(food.Id, default);
        }
        else
        {
            await s.OwnFoods.UpdateAsync(food.Id, Lentils with { Name = newName }, default);
        }

        (await LabelAsync()).Should().Be(label);
    }

    [Fact]
    public async Task The_kept_label_is_shown_in_the_language_of_the_app()
    {
        await using var s = await UserAsync();
        var food = await s.OwnFoods.AddAsync(Lentils with { Name = "Леща, сурова" }, default);
        await s.FoodLog.AddAsync([new NewEntry(Today.AddDays(-3), Meal.Lunch, food.Name, 200, food.Per100(), food.Id, EntrySource.Search)], default);
        await s.OwnFoods.UpdateAsync(food.Id, Lentils with { Name = "Леща, варена" }, default);
        await using var db = fixture.CreateContext(s.UserId);
        var entry = await db.FoodLog.Include(e => e.FoodItem).SingleAsync();
        using var scope = app.Services.CreateScope();
        var localizer = scope.ServiceProvider.GetRequiredService<Plate.Web.Features.Localization.Localizer>();

        localizer.Status(entry).Should().Be("raw");
        var before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("bg");
            localizer.Status(entry).Should().Be("сурова");
        }
        finally
        {
            CultureInfo.CurrentUICulture = before;
        }
    }

    [Fact]
    public async Task Saving_foods_of_which_one_was_deleted_names_it_and_saves_none()
    {
        await using var s = await UserAsync();
        var (kept, gone) = (await s.OwnFoods.AddAsync(Lentils, default), await s.OwnFoods.AddAsync(Lentils with { Name = "Айран" }, default));
        await s.OwnFoods.DeleteAsync(gone.Id, default);

        await s.Invoking(x => x.FoodLog.AddAsync([.. new[] { kept, gone }.Select(f => new NewEntry(Today, Meal.Lunch, f.Name, 100, f.Per100(), f.Id, EntrySource.Ai))], default))
            .Should().ThrowAsync<ValidationException>().WithMessage("Айран was deleted*");

        await using var db = fixture.CreateContext(s.UserId);
        (await db.FoodLog.CountAsync()).Should().Be(0);
    }

    private sealed class SqlCapture : DbCommandInterceptor
    {
        public List<string> Readers { get; } = [];
        public List<string> NonQueries { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Readers.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            NonQueries.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task Renaming_or_deleting_freezes_active_and_soft_deleted_entries_in_one_bulk_update_without_touching_other_users()
    {
        await using var s = await UserAsync();
        await using var other = await UserAsync();
        var renamed = await s.OwnFoods.AddAsync(Lentils with { Name = "Chicken raw" }, default);
        var deleted = await s.OwnFoods.AddAsync(Lentils with { Name = "Pork cooked" }, default);

        var day = Today.AddDays(-2);
        var activeEntry = new FoodLogEntry { UserId = s.UserId, Date = day, Meal = Meal.Lunch, Description = renamed.Name, Grams = 200, Kcal = 200, FoodItemId = renamed.Id, Source = EntrySource.Search, CreatedAt = DateTimeOffset.UtcNow };
        var softDeletedEntry = new FoodLogEntry { UserId = s.UserId, Date = day, Meal = Meal.Dinner, Description = renamed.Name, Grams = 150, Kcal = 150, FoodItemId = renamed.Id, Source = EntrySource.Search, CreatedAt = DateTimeOffset.UtcNow };
        var explicitStatusEntry = new FoodLogEntry { UserId = s.UserId, Date = day, Meal = Meal.Snack, Description = renamed.Name, Grams = 100, Kcal = 100, FoodItemId = renamed.Id, Status = "grilled", Source = EntrySource.Search, CreatedAt = DateTimeOffset.UtcNow };
        var deleteActiveEntry = new FoodLogEntry { UserId = s.UserId, Date = day, Meal = Meal.Lunch, Description = deleted.Name, Grams = 200, Kcal = 200, FoodItemId = deleted.Id, Source = EntrySource.Search, CreatedAt = DateTimeOffset.UtcNow };
        var deleteSoftDeletedEntry = new FoodLogEntry { UserId = s.UserId, Date = day, Meal = Meal.Dinner, Description = deleted.Name, Grams = 150, Kcal = 150, FoodItemId = deleted.Id, Source = EntrySource.Search, CreatedAt = DateTimeOffset.UtcNow };
        s.Db.FoodLog.AddRange(activeEntry, softDeletedEntry, explicitStatusEntry, deleteActiveEntry, deleteSoftDeletedEntry);
        await s.Db.SaveChangesAsync();
        await s.FoodLog.DeleteAsync(softDeletedEntry.Id, default);
        await s.FoodLog.DeleteAsync(deleteSoftDeletedEntry.Id, default);

        // Even if another account somehow had rows pointing at these foods, OwnerFilter must keep ExecuteUpdateAsync isolated.
        var otherRenamedEntry = new FoodLogEntry { UserId = other.UserId, Date = day, Meal = Meal.Lunch, Description = renamed.Name, Grams = 100, Kcal = 100, FoodItemId = renamed.Id, Source = EntrySource.Search, CreatedAt = DateTimeOffset.UtcNow };
        var otherDeletedEntry = new FoodLogEntry { UserId = other.UserId, Date = day, Meal = Meal.Dinner, Description = deleted.Name, Grams = 100, Kcal = 100, FoodItemId = deleted.Id, Source = EntrySource.Search, CreatedAt = DateTimeOffset.UtcNow };
        await using (var unscoped = fixture.CreateContext(null))
        {
            unscoped.FoodLog.AddRange(otherRenamedEntry, otherDeletedEntry);
            await unscoped.SaveChangesAsync();
        }

        var sql = new SqlCapture();
        await using (var db = fixture.CreateContext(s.UserId, null, sql))
        {
            var user = new FixedCurrentUser(s.UserId);
            var ownFoods = new OwnFoodService(db, user, new FoodItemService(db, user, new FakeFoodDatabase()), UserScope.SharedFoodsFor(db));
            await ownFoods.UpdateAsync(renamed.Id, Lentils with { Name = "Chicken cooked" }, default);
            await ownFoods.DeleteAsync(deleted.Id, default);
        }

        // Bulk ExecuteUpdateAsync must never load FoodLog rows into memory.
        sql.Readers.Should().NotContain(q => q.Contains("\"FoodLog\"", StringComparison.Ordinal));
        sql.NonQueries.Where(q => q.Contains("UPDATE \"FoodLog\"", StringComparison.Ordinal)).Should().HaveCount(2);

        // Restoring the soft-deleted entries via Undo brings back their frozen labels too.
        await s.Undo.RestoreAsync(UndoKind.Entry, softDeletedEntry.Id, default);
        await s.Undo.RestoreAsync(UndoKind.Entry, deleteSoftDeletedEntry.Id, default);

        await using var check = fixture.CreateContext(null);
        var entries = await check.FoodLog.IgnoreQueryFilters()
            .Where(e => new[] { activeEntry.Id, softDeletedEntry.Id, explicitStatusEntry.Id, deleteActiveEntry.Id, deleteSoftDeletedEntry.Id, otherRenamedEntry.Id, otherDeletedEntry.Id }.Contains(e.Id))
            .ToDictionaryAsync(e => e.Id);
        entries[activeEntry.Id].Status.Should().Be("raw");
        entries[softDeletedEntry.Id].Status.Should().Be("raw");
        entries[explicitStatusEntry.Id].Status.Should().Be("grilled");
        entries[deleteActiveEntry.Id].Status.Should().Be("cooked");
        entries[deleteActiveEntry.Id].FoodItemId.Should().BeNull();
        entries[deleteSoftDeletedEntry.Id].Status.Should().Be("cooked");
        entries[deleteSoftDeletedEntry.Id].FoodItemId.Should().BeNull();
        entries[otherRenamedEntry.Id].Status.Should().BeNull("ExecuteUpdateAsync must keep the owner query filter active");
        entries[otherDeletedEntry.Id].Status.Should().BeNull("ExecuteUpdateAsync must keep the owner query filter active");
    }

    [Fact]
    public async Task Failed_rename_rolls_back_the_status_freeze_on_active_and_soft_deleted_entries()
    {
        await using var s = await UserAsync();
        await s.OwnFoods.AddAsync(Lentils with { Name = "Existing", Barcode = "3800065402040" }, default);
        var food = await s.OwnFoods.AddAsync(Lentils with { Name = "Chicken raw" }, default);

        var day = Today.AddDays(-1);
        var active = new FoodLogEntry { UserId = s.UserId, Date = day, Meal = Meal.Lunch, Description = food.Name, Grams = 200, Kcal = 200, FoodItemId = food.Id, Source = EntrySource.Search, CreatedAt = DateTimeOffset.UtcNow };
        var softDeleted = new FoodLogEntry { UserId = s.UserId, Date = day, Meal = Meal.Dinner, Description = food.Name, Grams = 150, Kcal = 150, FoodItemId = food.Id, Source = EntrySource.Search, CreatedAt = DateTimeOffset.UtcNow };
        s.Db.FoodLog.AddRange(active, softDeleted);
        await s.Db.SaveChangesAsync();
        await s.FoodLog.DeleteAsync(softDeleted.Id, default);

        await s.Invoking(x => x.OwnFoods.UpdateAsync(food.Id, Lentils with { Name = "Chicken cooked", Barcode = "3800065402040" }, default))
            .Should().ThrowAsync<ValidationException>().WithMessage("You already have a food with that barcode.");

        await using var check = fixture.CreateContext(s.UserId);
        (await check.FoodItems.SingleAsync(f => f.Id == food.Id)).Name.Should().Be("Chicken raw");
        var rows = await check.FoodLog.IgnoreQueryFilters([AppDbContext.SoftDeleteFilter]).Where(e => e.FoodItemId == food.Id).ToListAsync();
        rows.Should().HaveCount(2).And.OnlyContain(e => e.Status == null);
    }

    [Fact]
    public async Task Update_and_delete_join_an_existing_transaction_and_roll_back_with_it()
    {
        await using var s = await UserAsync();
        var toUpdate = await s.OwnFoods.AddAsync(Lentils with { Name = "Chicken raw" }, default);
        var toDelete = await s.OwnFoods.AddAsync(Lentils with { Name = "Beef raw" }, default);
        var day = Today.AddDays(-1);
        var updateEntry = new FoodLogEntry { UserId = s.UserId, Date = day, Meal = Meal.Lunch, Description = toUpdate.Name, Grams = 200, Kcal = 200, FoodItemId = toUpdate.Id, Source = EntrySource.Search, CreatedAt = DateTimeOffset.UtcNow };
        var deleteEntry = new FoodLogEntry { UserId = s.UserId, Date = day, Meal = Meal.Dinner, Description = toDelete.Name, Grams = 200, Kcal = 200, FoodItemId = toDelete.Id, Source = EntrySource.Search, CreatedAt = DateTimeOffset.UtcNow };
        s.Db.FoodLog.AddRange(updateEntry, deleteEntry);
        await s.Db.SaveChangesAsync();

        await using (var tx = await s.Db.Database.BeginTransactionAsync())
        {
            await s.OwnFoods.UpdateAsync(toUpdate.Id, Lentils with { Name = "Chicken cooked" }, default);
            await s.OwnFoods.DeleteAsync(toDelete.Id, default);
            await tx.RollbackAsync();
        }

        await using var check = fixture.CreateContext(s.UserId);
        (await check.FoodItems.SingleAsync(f => f.Id == toUpdate.Id)).Name.Should().Be("Chicken raw");
        (await check.FoodItems.AnyAsync(f => f.Id == toDelete.Id)).Should().BeTrue();
        (await check.FoodLog.Where(e => e.Id == updateEntry.Id || e.Id == deleteEntry.Id).ToListAsync())
            .Should().HaveCount(2).And.OnlyContain(e => e.Status == null && e.FoodItemId != null);
    }
}
