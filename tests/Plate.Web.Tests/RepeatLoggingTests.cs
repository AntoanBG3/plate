using FluentAssertions;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Web.Features;
using Plate.Web.Features.Feedback;
using Plate.Web.Features.Food;
using Plate.Web.Features.Undo;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Tests;

/// <summary>SPEC 5.10 and 6.1: last amounts, the Recent order and usual foods, against a real database.</summary>
public class RepeatLoggingTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);

    [Theory]
    [InlineData("Egg spaghetti", "Спагети с яйца", 356, null, "cooked spaghetti", "спагети", FoodState.Cooked, "сварени", true)] // dry, sold like that
    [InlineData("Spaghetti, spinach, dry", "Спагети със спанак, сухи", 372, null, "cooked spaghetti", "сварени спагети", FoodState.Cooked, null, true)]
    [InlineData("Пилешко филе с подправки", "Пилешко филе с подправки", 107, FoodCategory.Meat, "grilled chicken breast", "пилешко филе", FoodState.Cooked, "на скара", true)]
    [InlineData("Пилешко филе Градус", "Пилешко филе Градус", 107, FoodCategory.Meat, "grilled chicken breast", "пилешко филе", FoodState.Cooked, "на скара", true)]
    [InlineData("Instant noodles Maggi with chicken", "Инстантни нудли Maggi с пиле", 461, FoodCategory.Dishes, "cooked noodles", "нудли", FoodState.Cooked, "сварени", true)] // the dry packet
    [InlineData("Pasta mix, classic beef, unprepared", "Паста микс с телешко, полуфабрикат, сух", 354, FoodCategory.Dishes, "cooked pasta", "pasta", FoodState.Cooked, "boiled", true)]
    [InlineData("White beans with vegetables", "Бял боб със зеленчуци", 75, FoodCategory.Dishes, "raw white beans", "суров бял боб", FoodState.Raw, null, true)]
    [InlineData("Chicken breast with potatoes", "Пилешко филе с картофи", 140, FoodCategory.Dishes, "chicken breast", "пилешко филе", FoodState.Cooked, null, false)] // a plate of food
    [InlineData("Chicken breast with potatoes, raw", "Пилешко филе с картофи, сурово", 100, FoodCategory.Dishes, "chicken breast", "пилешко филе", FoodState.Cooked, null, true)] // unless it says raw
    public void A_remembered_food_that_is_raw_or_dry_is_not_the_cooked_one(string name, string nameBg, int kcal, FoodCategory? category, string english, string typed, FoodState state, string? preparation, bool contradicts)
    {
        var item = new ParsedFoodItem(english, typed, 200, state, preparation, null, new Per100g(150, 5, 20, 2));

        RepeatLoggingService.Contradicts(item, new FoodItem { Name = name, NameBg = nameBg, KcalPer100g = kcal, Category = category, Source = FoodSource.Reference }).Should().Be(contradicts);
    }

    [Fact]
    public void A_remembered_recipe_is_not_dry_however_rich_it_is()
    {
        var item = new ParsedFoodItem("cooked pasta", "сварена паста", 300, FoodState.Cooked, null, null, new Per100g(150, 5, 20, 2));

        RepeatLoggingService.Contradicts(item, new FoodItem { Name = "Паста карбонара", KcalPer100g = 270, Source = FoodSource.Recipe }).Should().BeFalse();
    }

    private static async Task<int> SharedFoodAsync(UserScope s, string query) =>
        (await s.Foods.SearchAsync(query, 1, 0.3, default)).Single().Id;

    [Fact]
    public async Task Usual_foods_unused_for_180_days_are_purged()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var food = await SharedFoodAsync(s, "banana");
        var now = DateTimeOffset.UtcNow;
        s.Db.UsualFoods.AddRange(
            new UsualFood { UserId = s.UserId, Phrase = "old", FoodItemId = food, LastUsedAt = now.AddDays(-181) },
            new UsualFood { UserId = s.UserId, Phrase = "new", FoodItemId = food, LastUsedAt = now.AddDays(-179) });
        await s.Db.SaveChangesAsync();

        await SoftDeletePurge.PurgeFeedbackAsync(s.Db, now, default);

        (await s.Db.UsualFoods.Select(u => u.Phrase).ToListAsync()).Should().Equal("new");
    }

    [Fact]
    public async Task A_phrase_is_unique_per_account_only()
    {
        await using var a = new UserScope(fixture, await fixture.CreateUserAsync());
        await using var b = new UserScope(fixture, await fixture.CreateUserAsync());
        var food = await SharedFoodAsync(a, "banana");
        a.Db.UsualFoods.Add(new UsualFood { UserId = a.UserId, Phrase = "банан", FoodItemId = food, LastUsedAt = DateTimeOffset.UtcNow });
        b.Db.UsualFoods.Add(new UsualFood { UserId = b.UserId, Phrase = "банан", FoodItemId = food, LastUsedAt = DateTimeOffset.UtcNow });
        await a.Db.SaveChangesAsync();
        await b.Db.SaveChangesAsync();

        (await a.Db.UsualFoods.CountAsync()).Should().Be(1, "each account sees only its own");
        a.Db.UsualFoods.Add(new UsualFood { UserId = a.UserId, Phrase = "банан", FoodItemId = food, LastUsedAt = DateTimeOffset.UtcNow });
        await FluentActions.Awaiting(() => a.Db.SaveChangesAsync()).Should().ThrowAsync<DbUpdateException>();
    }

    private static NewEntry Entry(int food, decimal grams, Meal meal = Meal.Lunch, string name = "Banana") =>
        new(Today, meal, name, grams, new Per100g(89, 1.1m, 23, 0.3m), food, EntrySource.Search);

    [Fact]
    public async Task Last_amounts_come_from_this_accounts_entries_only()
    {
        await using var a = new UserScope(fixture, await fixture.CreateUserAsync());
        await using var b = new UserScope(fixture, await fixture.CreateUserAsync());
        var food = await SharedFoodAsync(a, "banana");
        await b.FoodLog.AddAsync([Entry(food, 300)], default);

        (await a.Repeat.LastAmountsAsync([food], default)).Should().BeEmpty();

        await a.FoodLog.AddAsync([Entry(food, 120)], default);
        await a.FoodLog.AddAsync([Entry(food, 150)], default);
        (await a.Repeat.LastAmountsAsync([food], default)).Should().Equal(new Dictionary<int, decimal> { [food] = 150 });
    }

    [Fact]
    public async Task Typed_suggestions_come_from_this_accounts_log_and_the_words_it_typed()
    {
        await using var a = new UserScope(fixture, await fixture.CreateUserAsync());
        await using var b = new UserScope(fixture, await fixture.CreateUserAsync());
        var banana = await SharedFoodAsync(a, "banana");
        await b.FoodLog.AddAsync([Entry(banana, 300, name: "Bananas, raw")], default);
        b.Db.UsualFoods.Add(new UsualFood { UserId = b.UserId, Phrase = "банан", FoodItemId = banana, LastUsedAt = DateTimeOffset.UtcNow });
        await b.Db.SaveChangesAsync();

        (await a.FoodLog.TypedSuggestionsAsync("банан", Today, Meal.Lunch, default)).Should().BeEmpty("another account's log and words are not this one's");
        (await a.FoodLog.TypedSuggestionsAsync("bananas", Today, Meal.Lunch, default)).Should().BeEmpty();

        await a.FoodLog.AddAsync([Entry(banana, 120, name: "Bananas, raw")], default);
        await a.FoodLog.AddAsync([new NewEntry(Today, Meal.Snack, "Christmas cookie", 60, new Per100g(470, 5, 60, 23), null, EntrySource.Ai)], default);
        a.Db.UsualFoods.Add(new UsualFood { UserId = a.UserId, Phrase = "банан", FoodItemId = banana, LastUsedAt = DateTimeOffset.UtcNow });
        await a.Db.SaveChangesAsync();

        var byWords = await a.FoodLog.TypedSuggestionsAsync("Банан", Today, Meal.Lunch, default);
        byWords.Should().ContainSingle().Which.Should().Match<RecentFood>(f => f.FoodItemId == banana && f.LastGrams == 120 && f.Description == "Bananas, raw");
        (await a.FoodLog.TypedSuggestionsAsync("bananas 150 g", Today, Meal.Lunch, default)).Single().LastGrams.Should().Be(150, "the weight typed wins");
        var estimate = (await a.FoodLog.TypedSuggestionsAsync("christmas", Today, Meal.Snack, default)).Single();
        (estimate.FoodItemId, estimate.LastGrams, estimate.Per100.Kcal).Should().Be(((int?)null, 60m, 470m));
        (await a.FoodLog.TypedSuggestionsAsync("банан, christmas cookie", Today, Meal.Lunch, default)).Should().BeEmpty("a list goes to the parser");
        (await a.FoodLog.TypedSuggestionsAsync("2 банана", Today, Meal.Lunch, default)).Should().BeEmpty("a count isn't a weight");
    }

    [Fact]
    public async Task Recent_lists_what_this_account_eats_at_the_meal_first()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var banana = await SharedFoodAsync(s, "banana");
        var apple = (await s.Foods.SearchAsync("apple", 5, 0.3, default)).First(f => f.Id != banana).Id;
        for (var i = 0; i < 3; i++)
        {
            await s.FoodLog.AddAsync([Entry(apple, 150, Meal.Dinner, "Apple")], default);
        }

        await s.FoodLog.AddAsync([Entry(banana, 120, Meal.Breakfast)], default);

        (await s.FoodLog.RecentsAsync(Today, Meal.Breakfast, default)).Select(r => r.FoodItemId).Should().Equal(banana, apple);
        (await s.FoodLog.RecentsAsync(Today, Meal.Dinner, default)).Select(r => r.FoodItemId).Should().Equal(apple, banana);
        (await s.FoodLog.RecentsAsync(Today, Meal.Breakfast, default))[0].LastGrams.Should().Be(120);
    }

    [Fact]
    public async Task Recent_ignores_other_accounts()
    {
        await using var a = new UserScope(fixture, await fixture.CreateUserAsync());
        await using var b = new UserScope(fixture, await fixture.CreateUserAsync());
        await b.FoodLog.AddAsync([Entry(await SharedFoodAsync(b, "banana"), 120, Meal.Breakfast)], default);

        (await a.FoodLog.RecentsAsync(Today, Meal.Breakfast, default)).Should().BeEmpty();
    }

    [Theory]
    [InlineData("200г извара", true)]
    [InlineData("извара", false)]
    [InlineData("една баница", false)]
    [InlineData("2 eggs", true)]
    [InlineData("две яйца", true)]
    public async Task The_fake_parser_marks_typed_amounts_and_counts(string text, bool given) =>
        (await new Plate.Web.Integrations.FakeFoodParser().ParseAsync(text, default)).Items.Single().AmountGiven.Should().Be(given);

    /// <summary>Parses, saves the first row as <paramref name="foodItemId"/> and remembers it, as the Confirm action does.</summary>
    private static async Task ConfirmAsync(UserScope s, string text, int foodItemId, bool include = true)
    {
        var outcome = await s.ParseRuns.ParseAsync(text, default);
        var row = outcome.Items[0];
        var saved = outcome.Items.Select((r, n) => new SavedItem(n == 0 ? include : false, r.Description, r.Grams, r.Per100, n == 0 ? foodItemId : r.FoodItemId)).ToList();
        var runId = await s.ParseRuns.ConfirmAsync(outcome.RunId, saved, default);
        if (include)
        {
            await s.FoodLog.AddAsync([new NewEntry(Today, Meal.Lunch, row.Description, row.Grams, row.Per100, foodItemId, EntrySource.Ai, ParseRunId: runId)], default);
        }

        await s.ParseRuns.RememberAsync(runId, saved, default);
    }

    /// <summary>A shared "извара" food that the ranking does not pick first, so only a remembered choice can explain it.</summary>
    private static async Task<int> HandPickedAsync(UserScope s)
    {
        var ranked = (await s.ParseRuns.ParseAsync("200г извара", default)).Items[0].FoodItemId;
        return (await s.Foods.SearchAsync("извара", 20, 0.3, default)).First(f => f.Id != ranked && !f.Own).Id;
    }

    [Fact]
    public async Task A_confirmed_food_is_proposed_again_for_the_same_words_with_its_amount()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var picked = await HandPickedAsync(s);
        await ConfirmAsync(s, "200г извара", picked);
        s.MatchDecider.Calls.Clear();

        var outcome = await s.ParseRuns.ParseAsync("Извара and banana", default);
        var item = outcome.Items[0];

        item.FoodItemId.Should().Be(picked);
        item.Usual.Should().BeTrue();
        item.Confidence.Should().Be(Confidence.High);
        item.Grams.Should().Be(200);
        item.Notes.Should().ContainSingle(n => n.Format == "Your usual amount, {0} g");
        s.MatchDecider.Calls.Single()[0].Candidates.Should().BeEmpty("a usual food is context for the decider, not a question");
        var run = await s.Db.ParseRuns.SingleAsync(r => r.Id == outcome.RunId);
        Plate.Web.Features.Feedback.FeedbackJson.Read<List<Plate.Web.Features.Feedback.ResolvedRow>>(run.Resolved)![0].Usual.Should().BeTrue();
    }

    [Fact]
    public async Task A_typed_amount_is_kept()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var picked = await HandPickedAsync(s);
        await ConfirmAsync(s, "200г извара", picked);

        var item = (await s.ParseRuns.ParseAsync("300г извара", default)).Items.Single();

        (item.FoodItemId, item.Grams, item.Usual).Should().Be(((int?)picked, 300m, true));
        item.Notes.Should().NotContain(n => n.Format == "Your usual amount, {0} g");
    }

    [Fact]
    public async Task Picking_another_food_once_moves_the_words_to_it()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var first = await HandPickedAsync(s);
        var second = (await s.Foods.SearchAsync("извара", 20, 0.3, default)).First(f => f.Id != first && !f.Own).Id;
        await ConfirmAsync(s, "200г извара", first);
        await ConfirmAsync(s, "извара", second);

        (await s.ParseRuns.ParseAsync("извара", default)).Items.Single().FoodItemId.Should().Be(second);
        (await s.Db.UsualFoods.CountAsync()).Should().Be(1);
    }

    [Theory]
    [InlineData(0.5, Confidence.Medium, false)]
    [InlineData(0.97, Confidence.High, true)]
    public async Task A_suggested_food_saved_unchanged_is_remembered_only_when_the_app_was_sure(double pickConfidence, Confidence shown, bool remembered)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Answer = q => StubMatchDecider.First(q, q[0].Candidates[0].Id, (decimal)pickConfidence);
        var suggested = (await s.ParseRuns.ParseAsync("200г извара", default)).Items[0];
        suggested.Confidence.Should().Be(shown);

        await ConfirmAsync(s, "200г извара", suggested.FoodItemId!.Value);

        (await s.Db.UsualFoods.CountAsync()).Should().Be(remembered ? 1 : 0,
            "a \"Check this\" row saved as it came is not the user choosing that food");
    }

    [Fact]
    public async Task Another_food_picked_on_a_check_this_row_is_remembered()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Answer = q => StubMatchDecider.First(q, q[0].Candidates[0].Id, 0.5m);
        var picked = await HandPickedAsync(s);

        await ConfirmAsync(s, "200г извара", picked);

        (await s.Db.UsualFoods.SingleAsync()).FoodItemId.Should().Be(picked);
    }

    [Fact]
    public async Task Changing_an_entrys_food_keeps_the_amount_and_moves_the_typed_words_to_it()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var suggested = (await s.ParseRuns.ParseAsync("200г извара", default)).Items[0].FoodItemId!.Value;
        await ConfirmAsync(s, "200г извара", suggested);
        var entry = await s.Db.FoodLog.SingleAsync();
        var otherId = await HandPickedAsync(s);
        var other = await s.Db.FoodItems.SingleAsync(f => f.Id == otherId);
        entry.Status = "fresh";
        await s.Db.SaveChangesAsync();

        var previous = await s.FoodLog.ChangeFoodAsync(entry.Id, other.Id, default);
        await s.ParseRuns.RememberChangedFoodAsync(entry.ParseRunId, previous, entry.Description, other.Id, default);

        await using var check = new UserScope(fixture, s.UserId);
        var changed = await check.Db.FoodLog.SingleAsync();
        previous.Should().Be(suggested);
        (changed.FoodItemId, changed.Grams, changed.Meal, changed.Status).Should().Be(((int?)other.Id, 200m, entry.Meal, (string?)null));
        changed.Kcal.Should().BeApproximately(other.KcalPer100g * 2, 0.5m);
        changed.Description.Should().Contain(other.Name);
        (await check.ParseRuns.ParseAsync("извара", default)).Items.Single().FoodItemId.Should().Be(other.Id, "the typed words now mean the food picked on the entry");
    }

    [Fact]
    public async Task Another_accounts_entry_or_private_food_cannot_be_put_on_an_entry()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        await using var other = new UserScope(fixture, await fixture.CreateUserAsync());
        var shared = await SharedFoodAsync(s, "banana");
        await s.FoodLog.AddAsync([new NewEntry(Today, Meal.Snack, "Banana", 120, new Per100g(89, 1.1m, 23, 0.3m), shared, EntrySource.Search)], default);
        var mine = await s.Db.FoodLog.SingleAsync();
        var hidden = await other.Foods.CreateManualAsync("Тайна храна", null, new Per100g(500, 1, 1, 50), null, share: false, default);

        await other.Invoking(o => o.FoodLog.ChangeFoodAsync(mine.Id, shared, default)).Should().ThrowAsync<NotFoundException>();
        await s.Invoking(x => x.FoodLog.ChangeFoodAsync(mine.Id, hidden.Id, default)).Should().ThrowAsync<NotFoundException>();
        (await s.Db.FoodLog.AsNoTracking().SingleAsync()).FoodItemId.Should().Be(shared);
    }

    [Fact]
    public async Task An_unticked_row_writes_nothing()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        await ConfirmAsync(s, "200г извара", await HandPickedAsync(s), include: false);

        (await s.Db.UsualFoods.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task The_same_words_twice_in_one_parse_write_one_row()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var a = await SharedFoodAsync(s, "banana");
        var b = (await s.Foods.SearchAsync("apple", 5, 0.3, default)).First(f => f.Id != a).Id;

        await s.Repeat.RememberAsync([("200г банан", a), ("банан", b)], default);

        (await s.Db.UsualFoods.SingleAsync()).FoodItemId.Should().Be(b, "the later row wins");
    }

    [Fact]
    public async Task Remembering_twice_keeps_one_row()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var food = await SharedFoodAsync(s, "banana");
        await s.Repeat.RememberAsync([("банан", food)], default);
        await using var again = new UserScope(fixture, s.UserId);

        await again.Repeat.RememberAsync([("банан", food)], default);

        (await s.Db.UsualFoods.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task A_usual_food_pointing_at_a_food_this_account_cannot_see_is_ignored()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        await using var other = new UserScope(fixture, await fixture.CreateUserAsync());
        var foreign = await other.Foods.CreateManualAsync("Извара от село", null, new Per100g(120, 14, 3, 6), null, share: false, default);
        s.Db.UsualFoods.Add(new UsualFood { UserId = s.UserId, Phrase = "извара", FoodItemId = foreign.Id, LastUsedAt = DateTimeOffset.UtcNow });
        await s.Db.SaveChangesAsync();

        var item = (await s.ParseRuns.ParseAsync("извара", default)).Items.Single();

        item.FoodItemId.Should().NotBe(foreign.Id);
        item.Usual.Should().BeFalse();
    }

    [Fact]
    public async Task Deleting_the_food_removes_its_usual_food()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var mine = await s.Foods.CreateManualAsync("Извара Верея", null, new Per100g(98, 11, 3.4m, 4.3m), null, share: false, default);
        await s.Repeat.RememberAsync([("извара", mine.Id)], default);

        s.Db.FoodItems.Remove(mine);
        await s.Db.SaveChangesAsync();

        (await s.Db.UsualFoods.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Without_a_run_nothing_is_remembered()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        await s.ParseRuns.RememberAsync(null, [new SavedItem(true, "Banana", 120, new Per100g(89, 1, 23, 0), await SharedFoodAsync(s, "banana"))], default);

        (await s.Db.UsualFoods.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task A_run_that_cannot_be_read_does_not_fail_the_confirm()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var food = await SharedFoodAsync(s, "banana");
        var runId = (await s.ParseRuns.ParseAsync("банан", default)).RunId!.Value;
        // jsonb rejects invalid JSON, so the run holds valid JSON of the wrong shape: numbers where items belong.
        await s.Db.Database.ExecuteSqlAsync($"""UPDATE "ParseRuns" SET "Parsed" = '[1]'::jsonb WHERE "Id" = {runId}""");
        await using var confirm = new UserScope(fixture, s.UserId);

        await confirm.ParseRuns.RememberAsync(runId, [new SavedItem(true, "Banana", 120, new Per100g(89, 1, 23, 0), food)], default);

        (await s.Db.UsualFoods.CountAsync()).Should().Be(0);
    }

    [Theory]
    [InlineData(FoodState.Cooked, false)]
    [InlineData(FoodState.Raw, true)]
    [InlineData(FoodState.NotApplicable, true)]
    public async Task A_usual_food_is_skipped_when_its_raw_or_cooked_state_contradicts_the_item(FoodState state, bool used)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var raw = (await s.Foods.SearchAsync("chicken breast boneless skinless raw", 10, 0.3, default))
            .First(f => FoodStates.FromName(f.Name, f.NameBg) == FoodState.Raw);
        const string name = "пилешко филе";
        await s.Repeat.RememberAsync([(name, raw.Id)], default);

        var matches = await s.Repeat.UsualMatchesAsync([new ParsedFoodItem(name, name, 200, state, null, null, new Per100g(100, 5, 15, 3))], default);

        if (used)
        {
            matches.Should().ContainSingle().Which.Value.Id.Should().Be(raw.Id);
        }
        else
        {
            matches.Should().BeEmpty("\"пилешко филе на скара\" must not become the raw fillet confirmed for \"пилешко филе\"");
        }
    }

    [Fact]
    public async Task Answering_after_cooking_for_meat_or_staple_is_remembered_when_later_parses_omit_the_state()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var cookedChicken = (await s.Foods.SearchAsync("chicken breast meat only cooked roasted", 10, 0.3, default))
            .First(f => FoodStates.Meat(f.Name) == "chicken breast" && FoodStates.OfMeat(f.Name, f.NameBg) == FoodState.Cooked);
        await s.Repeat.RememberAsync([("пилешка гърда", cookedChicken.Id)], default);

        // Parser defaults unstated meat to Raw: the remembered cooked cut must still win, while keeping the toggle available.
        var unstatedMeat = new ParsedFoodItem("chicken breast", "пилешка гърда", 200, FoodState.Raw, null, null, new Per100g(120, 22, 0, 2.6m), AmountGiven: true, GramsStated: true);
        var resolved = (await s.Matcher.ResolveAsync("200г пилешка гърда", [unstatedMeat], default)).Single();
        resolved.FoodItemId.Should().Be(cookedChicken.Id);
        resolved.Usual.Should().BeTrue();
        resolved.Choice.Should().NotBeNull();
        resolved.Choice!.Current.Should().Be(FoodState.Cooked);

        // Explicitly typing raw still skips the cooked usual food.
        var explicitRaw = unstatedMeat with { NameOriginal = "пилешка гърда", Preparation = "сурова" };
        (await s.Repeat.UsualMatchesAsync([explicitRaw], default)).Should().BeEmpty();

        // Same for staples: cooked oats saved for "oats" survives the parser's default Raw reading, but "dry oats" skips it.
        var cookedOats = (await s.Foods.SearchAsync("oats cooked with water", 10, 0.3, default))
            .First(f => FoodStates.OfStaple(f.Name, f.NameBg, f.Per100.Kcal) == FoodState.Cooked);
        await s.Repeat.RememberAsync([("oats", cookedOats.Id)], default);

        var unstatedOats = new ParsedFoodItem("oats", "oats", 100, FoodState.Raw, null, null, new Per100g(389, 17, 66, 7), AmountGiven: true, GramsStated: true);
        (await s.Repeat.UsualMatchesAsync([unstatedOats], default)).Should().ContainSingle().Which.Value.Id.Should().Be(cookedOats.Id);

        var dryOats = unstatedOats with { NameEn = "oats, dry" };
        (await s.Repeat.UsualMatchesAsync([dryOats], default)).Should().BeEmpty();
    }

    [Fact]
    public async Task An_AI_estimate_remembers_the_accounts_last_amount_when_typed_without_one()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        await using var other = new UserScope(fixture, await fixture.CreateUserAsync());
        var est = new Per100g(260, 10, 28, 12);
        await s.FoodLog.AddAsync([new NewEntry(Today, Meal.Lunch, "Палачинки с киноа и тахан", 400, est, null, EntrySource.Ai)], default);

        var parsed = new ParsedFoodItem("pancakes with quinoa and tahini", "палачинки с киноа и тахан", 150, FoodState.NotApplicable, null,
            "Estimated 150 g.", est, AmountGiven: false);
        var repeated = (await s.Matcher.ResolveAsync("палачинки с киноа и тахан", [parsed], default)).Single();
        repeated.FoodItemId.Should().BeNull();
        repeated.Grams.Should().Be(400);
        repeated.Count.Should().BeNull();
        repeated.Notes.Should().Contain(n => n.Format == "Your usual amount, {0} g");
        repeated.Notes.Should().Contain(n => n.Format.Contains("No database match"));
        repeated.Notes.Should().NotContain(n => n.Format == "Estimated 150 g.");

        // An explicit amount is never replaced, and another account never sees this amount.
        var explicitAmount = (await s.Matcher.ResolveAsync("250г палачинки с киноа и тахан", [parsed with { Grams = 250, AmountGiven = true, GramsStated = true }], default)).Single();
        explicitAmount.Grams.Should().Be(250);
        var foreign = (await other.Matcher.ResolveAsync("палачинки с киноа и тахан", [parsed], default)).Single();
        foreign.Grams.Should().Be(150);
    }

    [Fact]
    public async Task A_dish_logged_as_an_estimate_keeps_its_amount_once_the_database_has_it()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var est = new Per100g(260, 10, 28, 12);
        await s.FoodLog.AddAsync([new NewEntry(Today, Meal.Lunch, "Палачинки с лютеница и луканка", 400, est, null, EntrySource.Ai)], default);
        var parsed = new ParsedFoodItem("pancakes with lyutenitsa and lukanka", "палачинки с лютеница и луканка", 150, FoodState.NotApplicable, null,
            "Estimated 150 g.", est, AmountGiven: false);

        var matched = (await s.Matcher.ResolveAsync("палачинки с лютеница и луканка", [parsed], default)).Single();

        matched.FoodItemId.Should().NotBeNull();
        matched.Grams.Should().Be(400);
        matched.Notes.Should().Contain(n => n.Format == "Your usual amount, {0} g");

        // Once the food itself has been logged, its own last amount counts.
        await s.FoodLog.AddAsync([new NewEntry(Today, Meal.Lunch, "Палачинка с лютеница и луканка", 230, matched.Per100, matched.FoodItemId, EntrySource.Ai)], default);
        (await s.Matcher.ResolveAsync("палачинки с лютеница и луканка", [parsed], default)).Single().Grams.Should().Be(230);

        // Millilitres of an estimate are not grams of a food.
        await s.FoodLog.AddAsync([new NewEntry(Today, Meal.Lunch, "Супа от леща", 330, est, null, EntrySource.Ai, Unit: FoodUnit.Millilitres)], default);
        var soup = new ParsedFoodItem("lentil soup", "супа от леща", 300, FoodState.NotApplicable, null, null, est, AmountGiven: false);
        (await s.Matcher.ResolveAsync("супа от леща", [soup], default)).Single().Notes.Should().NotContain(n => n.Format.StartsWith("Your usual amount"));

        // Unless the row counts in ml too: the parser reads a soup as a liquid, also on a food stored per 100 g.
        var liquid = (await s.Matcher.ResolveAsync("супа от леща", [soup with { Liquid = true }], default)).Single();
        (liquid.FoodItemId.HasValue, liquid.Grams).Should().Be((true, 330m));
        liquid.Notes.Should().Contain(n => n.Format == "Your usual amount, {0} ml");
        await s.FoodLog.AddAsync([new NewEntry(Today, Meal.Lunch, "Гъбена супа", 280, est, null, EntrySource.Ai)], default);
        var mushroom = new ParsedFoodItem("mushroom soup", "гъбена супа", 300, FoodState.NotApplicable, null, null, est, AmountGiven: false, Liquid: true);
        (await s.Matcher.ResolveAsync("гъбена супа", [mushroom], default)).Single().Notes.Should().NotContain(n => n.Format.StartsWith("Your usual amount"));
    }
}
