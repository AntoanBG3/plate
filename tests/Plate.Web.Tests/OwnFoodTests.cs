using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Core.Time;
using Plate.Web.Features;
using Plate.Web.Features.Food;

namespace Plate.Web.Tests;

/// <summary>Your foods in Settings (SPEC 7, Your foods): the rules in the service, then the pages.</summary>
public class OwnFoodTests(PostgresFixture fixture) : IDisposable, IClassFixture<PostgresFixture>
{
    private readonly AppFactory app = new(fixture);

    public void Dispose() => app.Dispose();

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
        (await s.OwnFoods.ListAsync(null, FoodSort.Name, 1, default)).Items.Should().BeEmpty();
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
        var shared = await s.Foods.CreateManualAsync("Споделена", "3800065402033", new Per100g(50, 1, 10, 0), null, share: true, default);
        var recipe = new FoodItem { Name = "Супа", OwnerUserId = s.UserId, Source = FoodSource.Recipe, KcalPer100g = 40 };
        s.Db.FoodItems.Add(recipe);
        await s.Db.SaveChangesAsync();

        (await s.OwnFoods.ListAsync(null, FoodSort.Name, 1, default)).Items.Should().BeEmpty();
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
        (await fresh.OwnFoods.ListAsync(null, FoodSort.Name, 1, default)).Total.Should().Be(2);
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
}
