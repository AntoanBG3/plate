using FluentAssertions;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Web.Features.Food;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Tests;

/// <summary>Matching with the everyday foods (SPEC 6.1): defaults, vague words, and the options the decider gets.</summary>
public class EverydayFoodsTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static ParsedFoodItem Item(string english, string original, FoodState state = FoodState.NotApplicable, string? preparation = null) =>
        new(english, original, 100, state, preparation, null, new Per100g(999, 0, 0, 0));

    private static async Task<ConfirmItem> ResolveAsync(UserScope s, ParsedFoodItem item) =>
        (await s.Matcher.ResolveAsync(item.NameOriginal, [item], default)).Single();

    private static string NameOf(ConfirmItem row) => row.MatchedNameEn ?? row.MatchedName ?? "estimate";

    [Theory]
    [InlineData("sausage", "наденица", FoodState.Raw, "Pork sausage, link/patty, unprepared")]
    [InlineData("sausage", "sausage", FoodState.Cooked, "Pork sausage, link/patty, cooked, pan-fried")]
    [InlineData("sugar", "захар", FoodState.NotApplicable, "Sugars, granulated")]
    [InlineData("eggs", "яйца", FoodState.NotApplicable, "Egg, whole, raw, fresh")]
    [InlineData("eggs", "яйца", FoodState.Cooked, "Egg, whole, cooked, hard-boiled")]
    [InlineData("potatoes, boiled", "картофи", FoodState.NotApplicable, "Potatoes, boiled, cooked without skin, flesh, without salt")]
    [InlineData("passata", "пасата", FoodState.NotApplicable, "Tomato products, canned, puree, without salt added")]
    [InlineData("lasagna sheets", "lasagna sheets", FoodState.NotApplicable, "Pasta, dry, unenriched")]
    [InlineData("vegetable oil", "масло", FoodState.NotApplicable, "Butter, without salt")]
    [InlineData("polenta", "полента", FoodState.Cooked, "Cereals, corn grits, yellow, regular and quick, enriched, cooked with water, without salt")]
    [InlineData("polenta", "полента", FoodState.Raw, "Cornmeal, whole-grain, yellow")]
    [InlineData("veal", "телешко", FoodState.Raw, "Beef, chuck for stew, separable lean and fat, all grades, raw")]
    [InlineData("veal", "veal", FoodState.Raw, "Veal, composite of trimmed retail cuts, separable lean and fat, raw")]
    [InlineData("turkey, skinless", "пуешко", FoodState.Raw, "Turkey, whole, meat only, raw")] // was turkey egg
    [InlineData("milk, 3.6% fat", "мляко", FoodState.NotApplicable, "Milk, whole, 3.25% milkfat, without added vitamin A and vitamin D")]
    [InlineData("cooking cream", "сметана за готвене", FoodState.NotApplicable, "Cream, fluid, light (coffee cream or table cream)")]
    [InlineData("espresso", "еспресо", FoodState.NotApplicable, "Beverages, coffee, brewed, espresso, restaurant-prepared")]
    [InlineData("baked potatoes", "печени картофи", FoodState.Cooked, "Potatoes, baked, flesh and skin, without salt")]
    [InlineData("olives", "маслини", FoodState.NotApplicable, "Olives, ripe, canned (small-extra large)")]
    [InlineData("egg whites", "яйчени белтъци", FoodState.NotApplicable, "Egg, white, raw, fresh")]
    [InlineData("rice cakes", "оризовки", FoodState.NotApplicable, "Snacks, rice cakes, brown rice, plain, unsalted")]
    [InlineData("frankfurter", "кренвирши", FoodState.NotApplicable, "Frankfurter, meat")]
    [InlineData("pork neck", "свински врат", FoodState.Cooked, "Pork, fresh, shoulder, (Boston butt), blade (steaks), separable lean and fat, cooked, braised")]
    [InlineData("brown rice", "кафяв ориз", FoodState.Cooked, "Rice, brown, long-grain, cooked (Includes foods for USDA's Food Distribution Program)")]
    [InlineData("pistachios", "шам фъстък", FoodState.NotApplicable, "Nuts, pistachio nuts, dry roasted, with salt added")]
    [InlineData("sparkling water", "газирана вода", FoodState.NotApplicable, "Beverages, carbonated, club soda")]
    [InlineData("rakia", "ракия", FoodState.NotApplicable, "Alcoholic beverage, distilled, all (gin, rum, vodka, whiskey) 80 proof")]
    public async Task A_bare_word_gets_its_everyday_food_with_and_without_the_model(string english, string original, FoodState state, string expected)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Enabled = false;
        var ranked = await ResolveAsync(s, Item(english, original, state));
        NameOf(ranked).Should().Be(expected);
        ranked.Confidence.Should().Be(Confidence.High);

        s.MatchDecider.Enabled = true;
        s.MatchDecider.Answer = q => StubMatchDecider.First(q, q[0].Candidates[1].Id, 0.1m); // barely sure of something else
        NameOf(await ResolveAsync(s, Item(english, original, state))).Should().Be(expected);
        s.MatchDecider.Answer = q => StubMatchDecider.First(q, null, 0.5m);
        NameOf(await ResolveAsync(s, Item(english, original, state))).Should().Be(expected);

        var question = s.MatchDecider.Calls.Last().Single();
        question.Candidates[0].Name.Should().Be(expected, "the default leads the options");
        question.Candidates.Select(c => c.Id).Should().OnlyHaveUniqueItems().And.HaveCountLessThanOrEqualTo(50);
        question.Item.NameEn.Should().Be(expected, "the model is asked about the food the word means");
        question.Item.NameOriginal.Should().Be(original);
    }

    [Fact]
    public async Task A_sure_pick_of_the_models_still_beats_the_default()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Answer = q => StubMatchDecider.First(q, q[0].Candidates[3].Id, 0.9m);

        var row = await ResolveAsync(s, Item("sugar", "захар"));

        row.FoodItemId.Should().Be(s.MatchDecider.Calls.Single()[0].Candidates[3].Id);
    }

    [Theory]
    [InlineData("turkey sausage", "пуешка наденица")]
    [InlineData("vanilla sugar", "ванилова захар")]
    [InlineData("rye bread with seeds", "ръжен хляб със семена")]
    [InlineData("low-fat milk", "нискомаслено мляко")]
    public async Task A_word_more_leaves_the_ranking_alone(string english, string original)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Enabled = false;
        var ranking = new List<RankingInspection>();

        await s.Matcher.ResolveAsync(original, [Item(english, original)], default, inspectRanking: ranking);

        ranking.Single().Reason.Should().NotBe("everyday default");
    }

    [Fact]
    public async Task A_cooked_item_does_not_get_a_raw_only_default()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Enabled = false;
        var ranking = new List<RankingInspection>();

        await s.Matcher.ResolveAsync("зеле", [Item("cabbage", "зеле"), Item("cabbage", "зеле", FoodState.Cooked)], default, inspectRanking: ranking);

        ranking.Select(r => r.Reason == "everyday default").Should().Equal(true, false);
    }

    [Theory]
    [InlineData("grated kashkaval", "настърган кашкавал", "Cheese, kashkaval, cow's milk")]
    [InlineData("sliced sausage", "рязана наденица", "Pork sausage, link/patty, unprepared")] // as written, a liver sausage sold sliced
    [InlineData("sliced lasagna sheets", "sliced lasagna sheets", "Pasta, dry, unenriched")] // the retry finds no lasagna sheets either
    public async Task Cutting_words_do_not_hide_the_everyday_word(string english, string original, string expected)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        await AddReferenceAsync(s, "Кашкавал краве", "Cheese, kashkaval, cow's milk", 358);

        foreach (var withDecider in new[] { false, true })
        {
            s.MatchDecider.Enabled = withDecider;
            NameOf(await ResolveAsync(s, Item(english, original))).Should().Be(expected);
        }
    }

    [Fact]
    public async Task A_home_made_everyday_word_is_neither_dry_nor_less_vague()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Enabled = false;
        var words = EverydayFoods.Rows.Where(r => (r.Vague || r.Cooked is not null) && r.English.Count > 0 && r.Bulgarian.Count > 0)
            .SelectMany(r => new[] { "домашно ", "домашното " }.Select(form => (Row: r, Item: Item("homemade " + EverydayFoods.Plain(r.English[0]), form + EverydayFoods.Plain(r.Bulgarian[0]))))).ToList();

        var rows = (await s.Matcher.ResolveAsync("", words.Select(w => w.Item), default)).Zip(words, (row, word) => (Match: row, word.Row, Text: $"{word.Item.NameOriginal}: {NameOf(row)}, {row.Per100.Kcal} kcal"))
            .Where(r => r.Match.FoodItemId is not null).ToList();

        rows.Where(r => r.Row.Vague).Select(r => r.Text).Should().BeEmpty("a vague word stays vague");
        // Only a dry staple loses half of its energy per 100 g to the water it is cooked in.
        var kcal = await s.Db.FoodItems.Where(f => f.OwnerUserId == null && f.Source == FoodSource.Usda).GroupBy(f => f.Name).ToDictionaryAsync(g => g.Key, g => g.Max(f => f.KcalPer100g));
        rows.Where(r => !r.Row.Vague && r.Match.Per100.Kcal > 2 * kcal[r.Row.Cooked!.Value.Name]).Select(r => r.Text).Should().BeEmpty("what is made at home is ready to eat");
        rows.Should().Contain(r => r.Text.StartsWith("домашното пиле: Chicken"), "the others get their food");
    }

    [Fact]
    public async Task A_food_sold_cut_keeps_its_place()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Enabled = false;

        NameOf(await ResolveAsync(s, Item("chopped ham", "chopped ham"))).Should().StartWith("Ham, chopped");
    }

    // --- The account's own foods ---

    [Theory]
    [InlineData("Sugar", "sugar", "sugar")]
    [InlineData("Захар", "sugar", "захар")]
    [InlineData("Салата", "salad", "салата")]
    [InlineData("Салата", "salad", "salata")]
    [InlineData("Egg", "eggs", "eggs")] // not its exact name, but the ranking's supported match
    [InlineData("Sliced sausage", "sliced sausage", "sliced sausage")]
    public async Task The_accounts_own_food_of_that_name_wins(string own, string english, string original)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var food = await s.Foods.CreateManualAsync(own, null, new Per100g(123, 1, 2, 3), null, share: false, default);

        foreach (var withDecider in new[] { false, true })
        {
            s.MatchDecider.Enabled = withDecider;
            (await ResolveAsync(s, Item(english, original))).FoodItemId.Should().Be(food.Id);
        }
    }

    [Fact]
    public async Task An_own_food_among_the_options_keeps_the_question_as_written()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var own = await s.Foods.CreateManualAsync("Домашен бял хляб с мая", null, new Per100g(230, 8, 45, 2), null, share: false, default);

        await ResolveAsync(s, Item("bread", "хляб"));

        var question = s.MatchDecider.Calls.Single().Single();
        question.Candidates.Select(c => c.Id).Should().Contain(own.Id);
        question.Item.NameEn.Should().Be("bread", "the word may mean the account's bread");
    }

    [Theory]
    [InlineData("sugar", "захар")]
    [InlineData("salad", "салата")]
    public async Task The_usual_food_wins(string english, string original)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var banana = await s.Db.FoodItems.FirstAsync(f => f.Name == "Bananas, raw");
        s.Db.UsualFoods.Add(new UsualFood { UserId = s.UserId, Phrase = original, FoodItemId = banana.Id, LastUsedAt = DateTimeOffset.UtcNow });
        await s.Db.SaveChangesAsync();

        var row = await ResolveAsync(s, Item(english, original));

        row.FoodItemId.Should().Be(banana.Id);
        row.Usual.Should().BeTrue();
    }

    // --- Vague words ---

    [Theory]
    [InlineData("salad", "салата")]
    [InlineData("soup", "чорба")]
    [InlineData("sandwiches", "sandwiches")]
    [InlineData("vegetables", "нарязани зеленчуци")]
    [InlineData("doner kebab wrap", "голям дюнер")]
    [InlineData("sushi", "суши сет")]
    public async Task A_vague_word_is_an_estimate_and_costs_no_question(string english, string original)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Answer = q => StubMatchDecider.First(q, q[0].Candidates[0].Id, 0.99m);

        var row = await ResolveAsync(s, Item(english, original));

        row.FoodItemId.Should().BeNull();
        row.Confidence.Should().Be(Confidence.Low);
        s.MatchDecider.Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData("Моята супа", "soup", "супа")]
    [InlineData("Шопска салата", "salad", "салата")]
    [InlineData("Chicken soup", "soup", "soup")]
    public async Task A_vague_word_may_be_one_of_the_accounts_own_dishes(string own, string english, string original)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var food = await s.Foods.CreateManualAsync(own, null, new Per100g(123, 1, 2, 3), null, share: false, default);
        await s.Foods.CreateManualAsync("Супник " + original[..2], null, new Per100g(1, 0, 0, 0), null, share: false, default); // not of that kind

        s.MatchDecider.Answer = q => StubMatchDecider.First(q, food.Id, 0.6m);
        (await ResolveAsync(s, Item(english, original))).FoodItemId.Should().Be(food.Id);
        s.MatchDecider.Calls.Single().Single().Candidates.Select(c => c.Id).Should().Equal([food.Id], "no shared food is what a vague word means");

        foreach (var (pick, confidence) in new (int?, decimal)[] { (food.Id, 0.2m), (null, 0.4m) })
        {
            s.MatchDecider.Answer = q => StubMatchDecider.First(q, pick, confidence);
            (await ResolveAsync(s, Item(english, original))).FoodItemId.Should().BeNull();
        }

        s.MatchDecider.Enabled = false;
        s.MatchDecider.Calls.Clear();
        (await ResolveAsync(s, Item(english, original))).FoodItemId.Should().BeNull();
        s.MatchDecider.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task A_vague_word_with_a_word_more_is_matched_as_before()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        NameOf(await ResolveAsync(s, Item("tuna salad", "tuna salad"))).Should().Be("Fish, tuna salad");
    }

    // --- Foods this install lacks ---

    private static async Task AddReferenceAsync(UserScope s, string nameBg, string name, decimal kcal)
    {
        s.Db.FoodItems.Add(new FoodItem { Name = name, NameBg = nameBg, Source = FoodSource.Reference, KcalPer100g = kcal, ProteinPer100g = 18, CarbsPer100g = 2, FatPer100g = 24 });
        await s.Db.SaveChangesAsync();
    }

    [Fact]
    public async Task Without_the_reference_list_the_stand_in_is_used_and_with_it_the_food_itself()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Enabled = false;

        NameOf(await ResolveAsync(s, Item("curd cheese", "извара"))).Should().Be("Cheese, cottage, creamed, large or small curd");

        await AddReferenceAsync(s, "Извара", "Fresh curd cheese (Bulgarian izvara)", 154);
        NameOf(await ResolveAsync(s, Item("curd cheese", "извара"))).Should().Be("Fresh curd cheese (Bulgarian izvara)");
    }

    [Fact]
    public async Task A_row_without_its_food_or_a_stand_in_is_ignored()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var ranking = new List<RankingInspection>();

        await s.Matcher.ResolveAsync("айрян", [Item("ayran", "айрян")], default, inspectRanking: ranking);

        ranking.Single().Reason.Should().NotBe("everyday default");
        s.MatchDecider.Calls.Single().Single().Item.NameEn.Should().Be("ayran");
    }

    [Fact]
    public async Task Another_accounts_food_never_stands_in_for_a_shared_one()
    {
        await using var other = new UserScope(fixture, await fixture.CreateUserAsync());
        other.Db.FoodItems.Add(new FoodItem { Name = "Private", NameBg = "Айрян", Source = FoodSource.Reference, OwnerUserId = other.UserId, KcalPer100g = 1 });
        await other.Db.SaveChangesAsync();
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        (await s.Foods.SharedByNameAsync([new SharedFoodName(FoodSource.Reference, "Айрян")], default)).Should().BeEmpty();
    }

    [Fact]
    public async Task A_name_stored_twice_gives_its_first_row()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        await AddReferenceAsync(s, "Дубъл", "Second to none", 1);
        await AddReferenceAsync(s, "Дубъл", "Second", 2);
        var name = new SharedFoodName(FoodSource.Reference, "Дубъл");

        (await s.Foods.SharedByNameAsync([name], default))[name].KcalPer100g.Should().Be(1);
    }

    // --- The options the model sees ---

    [Theory]
    [InlineData("honey", "захар", "Honey", "Sugars, granulated")]
    [InlineData("bread", "захар", "Bread, white, commercially prepared", "Sugars, granulated")]
    [InlineData("milk", "брашно", "Milk, whole, 3.25% milkfat, without added vitamin A and vitamin D", "Wheat flour, white, all-purpose, enriched, unbleached")]
    public async Task Names_that_disagree_have_no_default_but_both_foods_among_the_options(string english, string original, string first, string second)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        await ResolveAsync(s, Item(english, original));

        var question = s.MatchDecider.Calls.Single().Single();
        question.Item.NameEn.Should().Be(english);
        question.Candidates.Select(c => c.Name).Should().Contain([first, second]);
        question.Candidates.Should().HaveCountLessThanOrEqualTo(50);
    }

    [Theory]
    [InlineData("chicken thigh skin", "пилешка кожа от бутчета")]
    [InlineData("beef mince 10% fat", "телешка кайма (10% мазнини)")]
    public async Task The_rankings_best_foods_are_always_among_the_options(string english, string original)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var ranking = new List<RankingInspection>();

        await s.Matcher.ResolveAsync(original, [Item(english, original)], default, inspectRanking: ranking);

        var options = s.MatchDecider.Calls.Single().Single().Candidates;
        options.Select(c => c.Id).Should().Contain(ranking.Single().Pool.Take(10).Select(f => f.Id));
        options.Should().HaveCountLessThanOrEqualTo(50);

        // As the app asks, without the inspection that ranks everything.
        await s.Matcher.ResolveAsync(original, [Item(english, original)], default);
        s.MatchDecider.Calls.Last().Single().Candidates.Select(c => c.Id).Should().Equal(options.Select(c => c.Id));
    }

    private static FoodMatch Food(int id, string name, string? nameBg = null) =>
        new(id, name, nameBg, null, 100, 1, 1, 1, null, null, null, false, false, 1);

    [Fact]
    public void Wanted_foods_replace_the_last_options_and_the_rest_keep_their_order()
    {
        var closest = Enumerable.Range(1, 50).Select(i => Food(i, $"Food {i}")).ToList();

        var options = FoodMatcher.Complete(closest, Food(30, "Food 30"), [Food(50, "Food 50"), Food(60, "Food 60"), Food(61, "Food 61"), Food(2, "Food 2")], "food");

        options.Select(f => f.Id).Should().Equal([30, .. Enumerable.Range(1, 29), .. Enumerable.Range(31, 17), 50, 60, 61]);
    }

    [Fact]
    public void The_same_product_of_another_maker_is_kept_as_the_wanted_one()
    {
        var closest = Enumerable.Range(1, 49).Select(i => Food(i, $"Food {i}")).Append(Food(50, "Лютеница", "Лютеница")).ToList();

        FoodMatcher.Complete(closest, null, [Food(70, "Лютеница", "Лютеница"), Food(71, "Pepper", "Чушка")], "лютеница")
            .Select(f => f.Id).Should().Equal([.. Enumerable.Range(1, 48), 50, 71]);
    }

    [Fact]
    public void A_wanted_product_already_among_the_options_under_another_maker_is_not_added_again()
    {
        var closest = new[] { Food(1, "Лютеница", "Лютеница"), Food(2, "Eggplant", "Патладжан") };

        FoodMatcher.Complete(closest, null, [Food(3, "Лютеница", "Лютеница"), Food(4, "Pepper", "Чушка")], "лютеница")
            .Select(f => f.Id).Should().Equal(1, 2, 4);
    }
}
