using System.Net;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Core.Time;
using Plate.Web.Data;
using Plate.Web.Features;
using Plate.Web.Features.Food;
using Plate.Web.Features.Localization;
using Plate.Web.Features.Undo;

namespace Plate.Web.Tests;

/// <summary>
/// A shared food corrected or no longer shared by the account that added it (SPEC 7, Your foods), and what that does to the
/// accounts that logged it: these are the only writes to other people's rows.
/// </summary>
public class SharedFoodChangeTests(AppFixture host) : IClassFixture<AppFixture>
{
    private readonly PostgresFixture fixture = host.Db;
    private readonly AppFactory app = host.App;

    private static DateOnly Today => UserClock.Today(DateTimeOffset.UtcNow, UserProfile.DefaultTimeZoneId);
    private static DateOnly Past => Today.AddDays(-3);

    private static OwnFoodInput Chicken(string name) => new(name, null, FoodCategory.Meat, FoodUnit.Grams, 120, 22, 0, 3, null, null, 150);

    /// <summary>A random valid EAN-13, so tests never collide on the barcode indexes.</summary>
    internal static string NewEan()
    {
        var digits = Enumerable.Range(0, 12).Select(i => i == 0 ? Random.Shared.Next(1, 10) : Random.Shared.Next(10)).ToArray();
        var sum = digits.Select((d, i) => i % 2 == 0 ? d : d * 3).Sum();
        return string.Concat(digits) + (10 - sum % 10) % 10;
    }

    private async Task<UserScope> UserAsync() => new(fixture, await fixture.CreateUserAsync());

    private static Task<FoodItem> ShareAsync(UserScope s, string name) =>
        s.Foods.CreateManualAsync(name, NewEan(), new Per100g(100, 20, 0, 2), 150, share: true, default, category: FoodCategory.Meat);

    /// <summary>What an account that uses the food has: entries with and without a status, a deleted one, a saved meal, a recipe, a scan and a usual food.</summary>
    private sealed record Uses(int Plain, int WithStatus, int Deleted, int SavedItem, int Recipe, int Scan);

    private static async Task<Uses> UseAsync(UserScope s, FoodItem food)
    {
        await s.FoodLog.AddAsync(
        [
            new NewEntry(Past, Meal.Lunch, food.Name, 200, food.Per100(), food.Id, EntrySource.Search),
            new NewEntry(Past, Meal.Dinner, food.Name, 100, food.Per100(), food.Id, EntrySource.Ai, Status: "grilled"),
            new NewEntry(Past, Meal.Snack, food.Name, 50, food.Per100(), food.Id, EntrySource.Search),
        ], default);
        var entries = await s.Db.FoodLog.OrderBy(e => e.Id).ToListAsync();
        await s.SavedMeals.SaveFromMealAsync(Past, Meal.Lunch, "Обяд", default);
        await s.FoodLog.DeleteAsync(entries[2].Id, default);
        var recipe = new Recipe
        {
            FoodItem = new FoodItem { Name = "Супа", OwnerUserId = s.UserId, AddedByUserId = s.UserId, Source = FoodSource.Recipe, KcalPer100g = 100 },
            Ingredients = [new RecipeIngredient { Description = food.Name, Grams = 200, FoodItemId = food.Id, KcalPer100g = food.KcalPer100g, ProteinPer100g = food.ProteinPer100g }],
        };
        var scan = new LabelScan { UserId = s.UserId, Model = "test/label", FoodItemId = food.Id, CreatedAt = DateTimeOffset.UtcNow };
        s.Db.Recipes.Add(recipe);
        s.Db.LabelScans.Add(scan);
        s.Db.UsualFoods.Add(new UsualFood { UserId = s.UserId, Phrase = "пилешко", FoodItemId = food.Id, LastUsedAt = DateTimeOffset.UtcNow });
        await s.Db.SaveChangesAsync();
        return new Uses(entries[0].Id, entries[1].Id, entries[2].Id, await s.Db.SavedMealItems.Select(i => i.Id).SingleAsync(), recipe.FoodItemId, scan.Id);
    }

    /// <summary>What the account sees of it: every logged, saved and cooked amount with its name, values and label.</summary>
    private async Task<List<string>> SeenAsync(UserScope s)
    {
        await using var db = fixture.CreateContext(s.UserId);
        using var scope = app.Services.CreateScope();
        var localizer = scope.ServiceProvider.GetRequiredService<Localizer>();
        var foods = await db.FoodItems.Where(f => f.Source == FoodSource.Manual).ToDictionaryAsync(f => f.Id);
        string? Label(string? status, int? foodId) => localizer.Status(new FoodLogEntry { Status = status, FoodItem = foodId is { } id ? foods.GetValueOrDefault(id) : null });
        var entries = await db.FoodLog.IgnoreQueryFilters([AppDbContext.SoftDeleteFilter]).OrderBy(e => e.Id).ToListAsync();
        var saved = await db.SavedMealItems.SingleAsync();
        var cooked = await db.RecipeIngredients.SingleAsync();
        return
        [
            .. entries.Select(e => $"{e.Meal} {e.Description} {e.Grams} {e.Unit} {e.Kcal} {e.ProteinG} {Label(e.Status, e.FoodItemId)}"),
            $"saved {saved.Description} {saved.Grams} {saved.Kcal} {Label(saved.Status, saved.FoodItemId)}",
            $"recipe {cooked.Description} {cooked.Grams} {cooked.KcalPer100g} {cooked.ProteinPer100g}",
        ];
    }

    private async Task<List<AdminAudit>> AuditAsync(FoodItem food)
    {
        await using var db = fixture.CreateContext(null);
        return await db.AdminAudit.Where(a => a.Target == $"#{food.Id} {food.Barcode}").OrderBy(a => a.Id).ToListAsync();
    }

    [Theory]
    [InlineData("Пилешко raw", "Пилешко", "raw")]
    [InlineData("Пилешко", "Пилешко raw", null)]
    public async Task A_correction_counts_from_the_next_log_and_changes_nothing_anyone_logged_before(string name, string renamed, string? label)
    {
        await using var s = await UserAsync();
        await using var b = await UserAsync();
        await using var c = await UserAsync();
        var food = await ShareAsync(s, name);
        UserScope[] accounts = [s, b, c];
        var before = new List<List<string>>();
        var uses = new List<Uses>();
        foreach (var account in accounts)
        {
            uses.Add(await UseAsync(account, food));
            before.Add(await SeenAsync(account));
        }

        before[1][0].Should().EndWith($" {label}");
        before[1][1].Should().EndWith(" grilled");
        before[1][3].Should().StartWith("saved").And.EndWith($" {label}");

        await s.OwnFoods.UpdateAsync(food.Id, Chicken(renamed), default);
        for (var i = 0; i < accounts.Length; i++)
        {
            (await SeenAsync(accounts[i])).Should().Equal(before[i]);
        }

        // Logged between the two changes, so it keeps what the food said then; the older ones keep what it said before.
        await using (var later = new UserScope(fixture, b.UserId))
        {
            var found = (await later.Foods.FindByBarcodeAsync(food.Barcode!, default))!;
            (found.Name, found.KcalPer100g).Should().Be((renamed, 120m));
            await later.FoodLog.AddAsync([new NewEntry(Today, Meal.Lunch, found.Name, 100, found.Per100(), found.Id, EntrySource.Barcode)], default);
            before[1] = await SeenAsync(b);
            before[1][3].Should().Contain($"{renamed} 100").And.Contain(" 120.0 ");
        }

        await s.OwnFoods.UpdateAsync(food.Id, Chicken(name), default);
        (await SeenAsync(b)).Should().Equal(before[1]);
        (await SeenAsync(c)).Should().Equal(before[2]);

        // Undo brings the deleted entry back with its label.
        await c.Undo.RestoreAsync(UndoKind.Entry, uses[2].Deleted, default);
        (await SeenAsync(c)).Should().Equal(before[2]);
        await using var db = fixture.CreateContext(null);
        (await db.FoodLog.IgnoreQueryFilters().Where(e => e.Id == uses[2].Deleted).Select(e => e.Status).SingleAsync()).Should().Be(label ?? "");
    }

    [Fact]
    public async Task Recent_offers_other_accounts_a_corrected_food_with_its_new_name_unit_and_values()
    {
        await using var s = await UserAsync();
        await using var b = await UserAsync();
        var food = await s.Foods.CreateManualAsync("Пиле raw", NewEan(), new Per100g(110, 20, 0, 2), 150, share: true, default, FoodUnit.Millilitres);
        // What b put right on Check foods stays until the food itself is corrected.
        await b.FoodLog.AddAsync([new NewEntry(Today, Meal.Lunch, "Моето пиле", 200, new Per100g(130, 20, 0, 2), food.Id, EntrySource.Ai)], default);
        async Task<List<RecentFood>> RecentAsync(string? typed = null)
        {
            await using var fresh = new UserScope(fixture, b.UserId);
            return typed is null ? await fresh.FoodLog.RecentsAsync(Today, Meal.Lunch, default) : await fresh.FoodLog.TypedSuggestionsAsync(typed, Today, Meal.Lunch, default);
        }

        var before = (await RecentAsync()).Should().ContainSingle().Subject;
        (before.Description, before.Per100.Kcal, before.Unit).Should().Be(("Моето пиле", 130m, FoodUnit.Millilitres));

        await s.OwnFoods.UpdateAsync(food.Id, Chicken("Пиле cooked"), default);

        foreach (var row in new[] { (await RecentAsync()).Single(), (await RecentAsync("пиле 200 г")).Single() })
        {
            (row.Description, row.Per100.Kcal, row.Unit, row.LastGrams).Should().Be(("Пиле cooked", 120m, FoodUnit.Grams, 200m), "a corrected value under the old name would be a third food");
        }
    }

    /// <summary>
    /// Saving a recipe takes the row that counts changes of foods, then its ingredients' foods for the foreign keys. A change
    /// that locked the food against those would wait for the row while the recipe waits for the food.
    /// </summary>
    [Fact]
    public async Task A_change_and_a_recipe_with_the_food_saved_at_the_same_time_both_succeed()
    {
        await using var s = await UserAsync();
        await using var b = await UserAsync();
        var food = await ShareAsync(s, "Пилешко");
        await using var open = await b.Db.Database.BeginTransactionAsync();
        var dish = new FoodItem { Name = "Супа", OwnerUserId = b.UserId, AddedByUserId = b.UserId, Source = FoodSource.Recipe, KcalPer100g = 100 };
        b.Db.FoodItems.Add(dish);
        await b.Db.SaveChangesAsync();

        var change = s.OwnFoods.UpdateAsync(food.Id, Chicken("Пилешко"), default);
        await fixture.WaitForLockAsync();
        b.Db.Recipes.Add(new Recipe { FoodItem = dish, Ingredients = [new RecipeIngredient { Description = food.Name, Grams = 200, FoodItemId = food.Id, KcalPer100g = 100 }] });
        await b.Db.SaveChangesAsync();
        await open.CommitAsync();

        (await change).KcalPer100g.Should().Be(120);
    }

    [Fact]
    public async Task A_change_is_audited_with_the_old_values_and_saving_the_same_form_again_is_not()
    {
        await using var s = await UserAsync();
        var food = await ShareAsync(s, "Пилешко филе");
        await s.OwnFoods.UpdateAsync(food.Id, new("Пилешко филе", null, FoodCategory.Meat, FoodUnit.Grams, 100.001m, 20, 0, 2, null, null, 150), default);
        (await AuditAsync(food)).Should().BeEmpty("nothing changed");

        await s.OwnFoods.UpdateAsync(food.Id, new("Пилешки гърди", null, FoodCategory.Meat, FoodUnit.Grams, 110, 20, 0, 2, 0.5m, null, null), default);

        var row = (await AuditAsync(food)).Should().ContainSingle().Subject;
        (row.Action, row.Detail).Should().Be(("shared-food-change", "was kcal 100, saturated none, serving 150, name \"Пилешко филе\""));
    }

    [Fact]
    public async Task Two_changes_at_once_follow_each_other()
    {
        await using var s = await UserAsync();
        var food = await ShareAsync(s, "Пилешко raw");
        await using var first = new UserScope(fixture, s.UserId);
        await using var second = new UserScope(fixture, s.UserId);

        await using var open = await first.Db.Database.BeginTransactionAsync();
        await first.OwnFoods.UpdateAsync(food.Id, Chicken("Пилешко boiled"), default);
        var waiting = second.OwnFoods.UpdateAsync(food.Id, Chicken("Пилешко"), default);
        await fixture.WaitForLockAsync();
        await open.CommitAsync();
        await waiting;

        (await AuditAsync(food)).Select(a => a.Detail).Should().Equal(
            "was kcal 100, protein 20, fat 2, name \"Пилешко raw\"", "was name \"Пилешко boiled\"");
    }

    [Fact]
    public async Task Only_the_account_that_added_a_shared_food_opens_and_changes_it_and_not_its_barcode()
    {
        var (owner, ownerId) = await app.SignedInUserAsync();
        var (other, _) = await app.SignedInUserAsync();
        await using var s = new UserScope(fixture, ownerId);
        var food = await ShareAsync(s, "Лютеница");
        var unknown = await ShareAsync(s, "Стара лютеница");
        await using (var db = fixture.CreateContext(null))
        {
            await db.FoodItems.Where(f => f.Id == unknown.Id).ExecuteUpdateAsync(f => f.SetProperty(x => x.AddedByUserId, (string?)null));
        }

        Dictionary<string, string> Form() => new()
        {
            ["name"] = "Лютеница, люта", ["barcode"] = NewEan(), ["unit"] = "Grams", ["kcal"] = "95", ["protein"] = "2", ["carbs"] = "12", ["fat"] = "4",
        };
        var (token, otherToken) = (await AppFactory.TokenAsync(owner, "/settings/foods/new"), await AppFactory.TokenAsync(other, "/settings/foods/new"));
        foreach (var (client, csrf, id) in new[] { (other, otherToken, food.Id), (owner, token, unknown.Id), (other, otherToken, unknown.Id) })
        {
            (await client.GetAsync($"/settings/foods/{id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
            foreach (var action in new[] { "", "/stop-sharing", "/delete" })
            {
                (await AppFactory.PostAsync(client, $"/settings/foods/{id}{action}", csrf, Form())).StatusCode.Should().Be(HttpStatusCode.NotFound);
            }
        }

        WebUtility.HtmlDecode(await other.GetStringAsync("/settings/foods")).Should().NotContain("Лютеница");
        WebUtility.HtmlDecode(await owner.GetStringAsync("/settings/foods")).Should().Contain("Лютеница").And.Contain("Meat · Per 100 g · Shared").And.NotContain("Стара");
        var page = WebUtility.HtmlDecode(await owner.GetStringAsync($"/settings/foods/{food.Id}"));
        page.Should().Contain(food.Barcode).And.NotContain("name=\"barcode\"").And.Contain("This changes it for everyone who logs it.")
            .And.Contain("/stop-sharing").And.NotContain("/delete");

        (await AppFactory.PostAsync(owner, $"/settings/foods/{food.Id}/delete", token)).StatusCode.Should().Be(HttpStatusCode.NotFound, "others may have logged it");
        AppFactory.IsRedirectTo(await AppFactory.PostAsync(owner, $"/settings/foods/{food.Id}", token, Form()), "/settings/foods").Should().BeTrue();
        await using var check = fixture.CreateContext(null);
        var saved = await check.FoodItems.SingleAsync(f => f.Id == food.Id);
        (saved.Name, saved.KcalPer100g, saved.Barcode, saved.OwnerUserId).Should().Be(("Лютеница, люта", 95m, food.Barcode, null));
        (await check.AdminAudit.SingleAsync(a => a.Target == $"#{food.Id} {food.Barcode}")).UserId.Should().Be(ownerId);
    }

    [Theory]
    [InlineData("Пилешко raw", "raw")]
    [InlineData("Пилешко", null)]
    public async Task Stop_sharing_hides_the_food_from_the_others_and_leaves_what_they_logged(string name, string? label)
    {
        var (owner, ownerId) = await app.SignedInUserAsync();
        var (other, otherId) = await app.SignedInUserAsync();
        await using var s = new UserScope(fixture, ownerId);
        await using var b = new UserScope(fixture, otherId);
        await using var c = await UserAsync();
        var tag = "Zq" + Guid.NewGuid().ToString("N")[..8];
        var food = await ShareAsync(s, $"{tag} {name}");
        var before = new List<List<string>>();
        var uses = new List<Uses>();
        foreach (var account in new[] { s, b, c })
        {
            uses.Add(await UseAsync(account, food));
            before.Add(await SeenAsync(account));
        }

        var search = $"/food/add?meal=Lunch&tab=search&q={tag}";
        var recent = "/food/add?meal=Lunch&tab=recent";
        (await other.GetStringAsync(search)).Should().Contain($"name=\"foodItemId\" value=\"{food.Id}\"");

        var token = await AppFactory.TokenAsync(owner, $"/settings/foods/{food.Id}");
        AppFactory.IsRedirectTo(await AppFactory.PostAsync(owner, $"/settings/foods/{food.Id}/stop-sharing", token), "/settings/foods").Should().BeTrue();

        // Search reads the names in memory, so this is also that they notice a change of owner.
        (await other.GetStringAsync(search)).Should().NotContain($"name=\"foodItemId\" value=\"{food.Id}\"");
        (await owner.GetStringAsync(search)).Should().Contain($"name=\"foodItemId\" value=\"{food.Id}\"");
        (await other.GetStringAsync(recent)).Should().Contain(tag, "what was logged can be logged again").And.NotContain($"name=\"foodItemId\" value=\"{food.Id}\"");
        (await owner.GetStringAsync(recent)).Should().Contain($"name=\"foodItemId\" value=\"{food.Id}\"");

        var accounts = new[] { s, b, c };
        for (var i = 0; i < accounts.Length; i++)
        {
            await using var now = new UserScope(fixture, accounts[i].UserId);
            (await SeenAsync(now)).Should().Equal(before[i]);
            var linked = i == 0 ? food.Id : (int?)null;
            (await now.Foods.FindByBarcodeAsync(food.Barcode!, default))?.Id.Should().Be(linked);
            (await now.Db.FoodLog.IgnoreQueryFilters([AppDbContext.SoftDeleteFilter]).Select(e => e.FoodItemId).ToListAsync()).Should().HaveCount(3).And.OnlyContain(id => id == linked);
            (await now.Db.SavedMealItems.SingleAsync()).FoodItemId.Should().Be(linked);
            (await now.Db.RecipeIngredients.SingleAsync()).FoodItemId.Should().Be(linked);
            (await now.Db.LabelScans.SingleAsync()).FoodItemId.Should().Be(linked);
            (await now.Db.UsualFoods.CountAsync()).Should().Be(i == 0 ? 1 : 0);
            (await now.FoodLog.TypedSuggestionsAsync("пилешко", Today, Meal.Lunch, default)).Count(f => f.FoodItemId == food.Id).Should().Be(i == 0 ? 1 : 0);
        }

        await c.Undo.RestoreAsync(UndoKind.Entry, uses[2].Deleted, default);
        await using var db = fixture.CreateContext(null);
        (await db.FoodLog.IgnoreQueryFilters().SingleAsync(e => e.Id == uses[2].Deleted)).Status.Should().Be(label);
        var row = (await AuditAsync(food)).Should().ContainSingle().Subject;
        (row.Action, row.Detail).Should().Be(("shared-food-unshare", $"was kcal 100, protein 20, carbs 0, fat 2, serving 150, unit Grams, category Meat, name \"{food.Name}\""));
        (row.UserId, row.Via).Should().Be((ownerId, AdminVia.Web));

        // Its barcode is free again: the next account that enters the product shares it anew.
        (await c.Foods.CreateManualAsync("Ново", food.Barcode, new Per100g(90, 18, 0, 2), null, share: true, default)).OwnerUserId.Should().BeNull();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task With_a_private_food_of_the_same_barcode_nothing_is_unshared(bool savedMeanwhile)
    {
        await using var s = await UserAsync();
        await using var b = await UserAsync();
        await using var c = await UserAsync();
        var food = await ShareAsync(s, "Пилешко raw");
        await UseAsync(b, food);
        await UseAsync(c, food);

        await using var private_ = new UserScope(fixture, s.UserId);
        await using var open = savedMeanwhile ? await private_.Db.Database.BeginTransactionAsync() : null;
        await private_.OwnFoods.AddAsync(Chicken("Мое") with { Barcode = food.Barcode }, default);
        await using var fresh = new UserScope(fixture, s.UserId);
        var unshare = fresh.OwnFoods.StopSharingAsync(food.Id, default);
        if (open is not null)
        {
            // The check before didn't see the uncommitted food; the index does once it is committed.
            await fixture.WaitForLockAsync();
            await open.CommitAsync();
        }

        await FluentActions.Awaiting(() => unshare).Should().ThrowAsync<ValidationException>().WithMessage("You already have a food with that barcode.");

        await using var db = fixture.CreateContext(null);
        (await db.FoodItems.SingleAsync(f => f.Id == food.Id)).OwnerUserId.Should().BeNull();
        var entries = await db.FoodLog.IgnoreQueryFilters().Where(e => e.FoodItemId == food.Id).ToListAsync();
        entries.Should().HaveCount(6).And.OnlyContain(e => e.Status == null || e.Status == "grilled");
        (await db.UsualFoods.IgnoreQueryFilters().CountAsync(u => u.FoodItemId == food.Id)).Should().Be(2);
        (await AuditAsync(food)).Should().BeEmpty();
    }
}
