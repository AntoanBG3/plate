using FluentAssertions;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Web.Features.Food;

namespace Plate.Web.Tests;

public class ProductVariantTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Brand_in_its_own_column_finds_only_the_visible_product_of_the_named_type()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var other = await fixture.CreateUserAsync();
        var wanted = new FoodItem { Name = "Skyr", Brand = "Meadow Mountain Dairy", Source = FoodSource.Manual };
        s.Db.FoodItems.AddRange(wanted,
            new FoodItem { Name = "Meadow Mountain Dairy", Brand = "Other", NameBg = "Лимонада", Source = FoodSource.Manual },
            new FoodItem { Name = "Lemonade", Brand = wanted.Brand, Source = FoodSource.Manual },
            new FoodItem { Name = "Meadow Mountain Dairy skyr", OwnerUserId = other, Source = FoodSource.Manual });
        await s.Db.SaveChangesAsync();
        s.MatchDecider.Enabled = false;
        var name = "Meadow Mountain Dairy skyr";
        var row = (await s.Matcher.ResolveAsync(name, [new ParsedFoodItem(name, name, 150, FoodState.NotApplicable, null, null, new Per100g(90, 8, 4, 1))], default)).Single();
        row.FoodItemId.Should().Be(wanted.Id);
    }

    [Theory]
    [InlineData("Nonfat yogurt", "danone fat free yogurt")]
    [InlineData("Fat-free yogurt", "danone nonfat yogurt")]
    [InlineData("Кисело мляко", "danone кисело мляко без захар")]
    public void A_variant_of_two_words_does_not_count_as_the_product(string name, string query) =>
        ProductVariants.Compatible(name, "Danone", query).Should().BeTrue();

    [Fact]
    public async Task The_cola_product_alias_excludes_other_drinks_from_the_manufacturer()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Enabled = false;
        var item = new ParsedFoodItem("Coca-Cola", "Coca-Cola", 330, FoodState.NotApplicable, null, null, new Per100g(42, 0, 10, 0));
        var result = (await s.Matcher.ResolveAsync("Coca-Cola", [item], default)).Single();
        result.MatchedName.Should().ContainEquivalentOf("cola");
        result.Per100.Kcal.Should().BeInRange(35, 48);
        result.MatchedName.Should().NotContainEquivalentOf("lemonade");
    }

    [Fact]
    public async Task After_an_unsure_none_plain_tofu_is_not_fried_tofu()
    {
        // Matchbench c48: the production decider said "none" at 0.36 for "150g tofu", and the ranking's fried tofu stood.
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Answer = q => StubMatchDecider.First(q, null, 0.36m);
        var item = new ParsedFoodItem("tofu", "tofu", 150, FoodState.NotApplicable, null, null, new Per100g(80, 8, 2, 5));

        var row = (await s.Matcher.ResolveAsync("150g tofu", [item], default)).Single();

        row.FoodItemId.Should().NotBeNull();
        (row.MatchedNameEn ?? row.MatchedName).Should().ContainEquivalentOf("tofu").And.NotContainEquivalentOf("fried");
    }

    [Theory]
    [InlineData("Beverages, The COCA-COLA company, Minute Maid, Lemonade", "cola", true)]
    [InlineData("Beverages, COCA-COLA, POWERADE, lemon-lime flavored, ready-to-drink", "cola", true)]
    [InlineData("Beverages, carbonated, cola, regular", "cola", false)]
    [InlineData("Candies, MARS SNACKFOOD US, SNICKERS CRUNCHER", "snickers", false)]
    public void A_food_named_only_in_its_maker_field_is_not_that_food(string name, string query, bool onlyMaker) =>
        ProductVariants.MatchesOnlyItsMaker(name, query).Should().Be(onlyMaker);

    [Theory]
    [InlineData("tofu", "Tofu, prepared with calcium sulfate", "Tofu, fried")]
    [InlineData("fried tofu", "Tofu, fried", "Tofu, prepared with calcium sulfate")]
    [InlineData("кисело мляко 2%", "Кисело мляко, 2% масленост", "Кисело мляко 4%")]
    [InlineData("vanilla skyr", "Skyr, vanilla flavour", "Skyr, strawberry")]
    public void Requested_variant_outranks_the_alternative(string query, string wanted, string other)
    {
        static FoodMatch Match(string name) => new(1, name, name, null, 100, 0, 0, 0, null, null, null, false, false, 1);
        FoodMatcher.Rank(Match(wanted), query, FoodState.NotApplicable)
            .Should().BeGreaterThan(FoodMatcher.Rank(Match(other), query, FoodState.NotApplicable));
    }

    [Theory]
    [InlineData("Айрян, Верея", "Ayran, Vereya", "Верея", "айрян", true)]
    [InlineData("Айрян, Верея", "Ayran, Vereya", "Верея", "айрян верея", false)]
    [InlineData("Айрян, Верея", "Ayran, Vereya", "Верея", "ayran vereya", false)]
    [InlineData("Айрян", "Ayran", "Верея", "айрян", false)]
    [InlineData("Дюнер боул с пилешко, ориз, Аладин", "Doner bowl", "Аладин", "дюнер", true)]
    [InlineData("Ориз, бял", "Rice, white", null, "ориз", false)]
    public void A_name_that_ends_in_a_maker_nobody_wrote(string nameBg, string name, string? brand, string query, bool unnamed) =>
        ProductVariants.UnnamedMaker(name, nameBg, brand, query).Should().Be(unnamed);

    [Fact]
    public void The_plain_food_comes_before_a_makers_unless_the_maker_is_named()
    {
        // Matchbench c107: "пилешко филе на скара" became a maker's pack once the makers' foods were in.
        var plain = new FoodMatch(1, "Chicken fillet, grilled", "Пилешко филе, на скара", null, 151, 31, 0, 3, null, null, null, false, false, 0.8);
        var makers = new FoodMatch(2, "Grilled chicken fillet, Medkovets", "Пилешко филе на скара, Медковец", "Медковец", 107, 21, 0, 3, null, null, null, false, false, 0.8);
        double Rank(FoodMatch food, string query) => FoodMatcher.Rank(food, query, FoodState.Cooked, bulgarian: true);

        Rank(plain, "пилешко филе на скара").Should().BeGreaterThan(Rank(makers, "пилешко филе на скара"));
        Rank(makers, "пилешко филе на скара медковец").Should().BeGreaterThan(Rank(plain, "пилешко филе на скара медковец"));
    }

    [Theory]
    [InlineData("Чийзбургер McDonald's", "mcdonald's cheeseburger", true)]
    [InlineData("Шоколадов десерт Snickers", "snickers", true)]
    [InlineData("Чийзбургер", "mcdonald's cheeseburger", false)]
    [InlineData("Чийзбургер McDonald's", "cheeseburger", false)]
    public void A_product_known_by_its_own_name_is_named_by_it(string nameBg, string query, bool named) =>
        ProductVariants.Names(new FoodMatch(1, nameBg, nameBg, null, 100, 1, 1, 1, null, null, null, false, false, 1), query).Should().Be(named);

    [Fact]
    public void Zero_is_a_variant_in_Cyrillic_too()
    {
        ProductVariants.Adjustment("Кока-Кола Зеро", null, "кола").Should().Be(-0.25);
        ProductVariants.Adjustment("Кока-Кола Зеро", null, "кола зеро").Should().Be(0.25);
    }

    [Theory]
    [InlineData("7 Days", "кроасан 7days", true)]
    [InlineData("7days", "кроасан 7 days", true)]
    [InlineData("7 days", "кроасан 7 Days", true)]
    [InlineData("Coca-Cola", "coca cola zero", true)]
    [InlineData("7 Days", "кроасан", false)]
    [InlineData("Days", "7days", false)]
    public void A_brand_is_named_with_or_without_its_spaces(string brand, string query, bool named) =>
        ProductVariants.NamedBrand(brand, query).Should().Be(named);

    [Fact]
    public void A_brand_written_together_earns_the_brand_bonus()
    {
        // QA 2026-11-24 M3: "кроасан 7days" gave the 7 Days croissants no brand credit, so a USDA apple croissant won.
        ProductVariants.Adjustment("Кроасан с крем брюле", "7 Days", "кроасан 7days").Should().Be(0.45);
        ProductVariants.Adjustment("Кроасан с крем брюле", "7 Days", "кроасан 7 days").Should().Be(0.45);
    }

    [Theory]
    [InlineData("oil", true)]
    [InlineData("vegetable oil", true)]
    [InlineData("cooking oil", true)]
    [InlineData("salad oil", true)]
    [InlineData("frying oil", true)]
    [InlineData("neutral oil", true)]
    [InlineData("all-purpose oil", true)]
    [InlineData("oil, vegetable", true)]
    [InlineData("oil, salad or cooking", true)]
    [InlineData("refined vegetable oil", true)]
    [InlineData("100% vegetable oil", true)]
    [InlineData("vegetable oil, raw", true)]
    [InlineData("the vegetable oil", true)]
    [InlineData("fresh vegetable oil", true)]
    [InlineData("organic vegetable oil", true)]
    [InlineData("unrefined vegetable oil", true)]
    [InlineData("light vegetable oil", true)]
    [InlineData("light cooking oil", true)]
    [InlineData("олио", true)]
    [InlineData("олиото", true)]
    [InlineData("растително олио", true)]
    [InlineData("растително масло", true)]
    [InlineData("олио за готвене", true)]
    [InlineData("олио за печене", true)]
    [InlineData("рафинирано олио", true)]
    [InlineData("нерафинирано олио", true)]
    [InlineData("био олио", true)]
    [InlineData("light oil", false)]
    [InlineData("20% vegetable oil", false)]
    [InlineData("salad and oil", false)]
    [InlineData("oil and salad", false)]
    [InlineData("салата и олио", false)]
    [InlineData("олио и салата", false)]
    [InlineData("palm kernel oil", false)]
    [InlineData("vegetable oil, palm kernel", false)]
    [InlineData("palm oil", false)]
    [InlineData("coconut oil", false)]
    [InlineData("olive oil", false)]
    [InlineData("extra virgin olive oil", false)]
    [InlineData("sunflower oil", false)]
    [InlineData("canola oil", false)]
    [InlineData("зехтин", false)]
    [InlineData("кокосово масло", false)]
    [InlineData("палмово масло", false)]
    [InlineData("масло", false)]
    [InlineData("краве масло", false)]
    [InlineData("слънчогледово олио", false)]
    [InlineData("олио Калиакра", false)]
    [InlineData("cooking oil spray", false)]
    [InlineData("vegetable oil spread", false)]
    public void Unspecified_cooking_oil_matches_only_generic_oil_phrases(string query, bool unspecified) =>
        ProductVariants.IsUnspecifiedOil(query).Should().Be(unspecified);

    [Theory]
    [InlineData("oil", "oil", "2-3 tbsp oil")]
    [InlineData("vegetable oil", "oil", "2-3 tbsp oil")]
    [InlineData("vegetable oil", "vegetable oil", "2-3 tbsp vegetable oil")]
    [InlineData("cooking oil", "oil", "2-3 tbsp oil")]
    [InlineData("cooking oil", "cooking oil", "2-3 tbsp cooking oil")]
    [InlineData("vegetable oil", "олио", "10 г олио")]
    [InlineData("oil", "олио", "10 г олио")]
    [InlineData("олио", "олио", "10 г олио")]
    [InlineData("sunflower oil", "олио", "10 г олио")]
    [InlineData("vegetable oil", "олиото", "10 г от олиото")]
    [InlineData("олиото", "олиото", "10 г от олиото")]
    [InlineData("vegetable oil", "олио за печене", "10 г олио за печене")]
    [InlineData("олио за печене", "олио за печене", "10 г олио за печене")]
    [InlineData("vegetable oil", "нерафинирано олио", "10 г нерафинирано олио")]
    [InlineData("нерафинирано олио", "нерафинирано олио", "10 г нерафинирано олио")]
    [InlineData("vegetable oil", "био олио", "10 г био олио")]
    [InlineData("био олио", "био олио", "10 г био олио")]
    [InlineData("olio", "olio", "10g olio")]
    public async Task Unspecified_oil_matches_sunflower_oil_in_ranking_and_shortlist(string nameEn, string nameOriginal, string text)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Enabled = false;
        var item = new ParsedFoodItem(nameEn, nameOriginal, 37, FoodState.NotApplicable, null, null, new Per100g(884, 0, 0, 100, 0, 10));
        var trace = new List<MatchTrace>();

        var row = (await s.Matcher.ResolveAsync(text, [item], default, trace)).Single();

        row.FoodItemId.Should().NotBeNull();
        row.Confidence.Should().Be(Confidence.High);
        (row.MatchedNameEn ?? row.MatchedName).Should().ContainEquivalentOf("sunflower");
        row.Per100.SaturatedFat.Should().BeInRange(8m, 15m);
        row.Typed.Should().Be(nameOriginal);
        trace.Single().Top.Should().NotContain(t => t.Name.Contains("palm kernel", StringComparison.OrdinalIgnoreCase));

        // With an unsure decider "none" (as seen live for "vegetable oil"), the shortlist offers sunflower oil first,
        // excludes palm kernel / oat / ENOVA, and the fallback still resolves to sunflower oil.
        s.MatchDecider.Enabled = true;
        s.MatchDecider.Answer = q => StubMatchDecider.First(q, null, 0.72m);
        var withDecider = (await s.Matcher.ResolveAsync(text, [item], default)).Single();

        var question = s.MatchDecider.Calls.Single().Single();
        question.Item.NameEn.Should().Be("sunflower oil");
        question.Candidates.First().Name.Should().MatchRegex("(?i)sunflower|слънчоглед");
        question.Candidates.Should().Contain(c => c.Name.Contains("sunflower", StringComparison.OrdinalIgnoreCase));
        question.Candidates.Should().NotContain(c => c.Name.Contains("palm kernel", StringComparison.OrdinalIgnoreCase)
            || c.Name.Equals("Oil, oat", StringComparison.OrdinalIgnoreCase)
            || c.Name.Contains("ENOVA", StringComparison.OrdinalIgnoreCase));
        withDecider.FoodItemId.Should().Be(row.FoodItemId);
        withDecider.Typed.Should().Be(nameOriginal);
    }

    [Theory]
    [InlineData("vegetable oil", "зехтин екстра върджин", null)]
    [InlineData("vegetable oil", "кокосово олио", "Oil, coconut")]
    [InlineData("vegetable oil", "рапично масло", "canola")]
    [InlineData("oil", "olive oil", "Oil, olive")]
    [InlineData("cooking oil", "cooking oil spray", "PAM cooking spray")]
    [InlineData("vegetable oil", "зехтин", "Oil, olive")]
    [InlineData("vegetable oil", "кокосово масло", "Oil, coconut")]
    [InlineData("vegetable oil", "палмово масло", "Oil, palm")]
    [InlineData("extra virgin olive oil", "олио", null)]
    [InlineData("extra virgin olive oil", "oil", null)]
    [InlineData("olive oil", "олио", "Oil, olive")]
    [InlineData("extra virgin olive oil", "olio", null)] // the Cyrillic reading "олио" must not bring in any other oil
    public async Task Mixed_specific_and_generic_oil_names_use_the_specific_name_alone(string nameEn, string nameOriginal, string? expectedFood)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Enabled = false;
        var item = new ParsedFoodItem(nameEn, nameOriginal, 15, FoodState.NotApplicable, null, null, new Per100g(884, 0, 0, 100));

        var off = (await s.Matcher.ResolveAsync(nameOriginal, [item], default)).Single();

        s.MatchDecider.Enabled = true;
        s.MatchDecider.Answer = q => StubMatchDecider.First(q, null, 0.72m);
        var withDecider = (await s.Matcher.ResolveAsync(nameOriginal, [item], default)).Single();

        var question = s.MatchDecider.Calls.Single().Single();
        question.Item.NameEn.Should().Be(nameEn, "a specific oil or butter in either field must not rewrite the decider question to sunflower oil");
        question.Candidates.First().Name.Should().NotMatchRegex("(?i)sunflower|слънчоглед");

        foreach (var row in new[] { off, withDecider })
        {
            if (expectedFood is null)
            {
                row.FoodItemId.Should().BeNull("an unsupported specific name must become an estimate rather than a wrong oil");
                row.Confidence.Should().Be(Confidence.Low);
            }
            else
            {
                row.FoodItemId.Should().NotBeNull();
                var matched = row.MatchedNameEn ?? row.MatchedName!;
                matched.Should().ContainEquivalentOf(expectedFood);
                matched.Should().NotMatchRegex("(?i)palm kernel|oil, oat|rice bran|enova|sunflower|слънчоглед");
            }
        }
    }

    [Fact]
    public async Task Bulgarian_butter_beside_a_generic_oil_name_is_neither_the_default_oil_nor_palm_kernel_oil()
    {
        // "масло" is butter. The ranking doesn't find butter from it yet, so only the wrong answers are pinned.
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Enabled = false;
        var item = new ParsedFoodItem("vegetable oil", "масло", 15, FoodState.NotApplicable, null, null, new Per100g(884, 0, 0, 100));

        var row = (await s.Matcher.ResolveAsync("масло", [item], default)).Single();

        (row.MatchedNameEn ?? row.MatchedName ?? "").Should().NotMatchRegex("(?i)palm kernel|sunflower|слънчоглед");
    }

    [Theory]
    [InlineData("light oil", "light oil")]
    [InlineData("salad and oil", "salad and oil")]
    [InlineData("salad and oil", "салата и олио")]
    public async Task Non_generic_oil_phrases_are_not_defaulted_to_sunflower_oil(string nameEn, string nameOriginal)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Answer = q => StubMatchDecider.First(q, null, 0.72m);
        var item = new ParsedFoodItem(nameEn, nameOriginal, 100, FoodState.NotApplicable, null, null, new Per100g(200, 2, 5, 18));

        var row = (await s.Matcher.ResolveAsync(nameOriginal, [item], default)).Single();

        if (s.MatchDecider.Calls.Count > 0)
        {
            s.MatchDecider.Calls.Single().Single().Item.NameEn.Should().Be(nameEn);
        }

        if (row.MatchedName is not null)
        {
            (row.MatchedNameEn ?? row.MatchedName).Should().NotMatchRegex("(?i)sunflower|слънчоглед");
        }
    }

    [Theory]
    [InlineData("palm kernel oil", "palm kernel oil", "palm kernel")]
    [InlineData("vegetable oil, palm kernel", "vegetable oil, palm kernel", "palm kernel")]
    [InlineData("coconut oil", "coconut oil", "coconut")]
    [InlineData("olive oil", "olive oil", "olive")]
    [InlineData("olive oil", "зехтин", "olive")]
    public async Task Specific_oils_still_match_their_own_food(string nameEn, string nameOriginal, string expectedEn)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Enabled = false;
        var item = new ParsedFoodItem(nameEn, nameOriginal, 15, FoodState.NotApplicable, null, null, new Per100g(884, 0, 0, 100));

        var row = (await s.Matcher.ResolveAsync(nameOriginal, [item], default)).Single();

        row.FoodItemId.Should().NotBeNull();
        (row.MatchedNameEn ?? row.MatchedName).Should().ContainEquivalentOf(expectedEn);
    }

    [Theory]
    [InlineData("Vegetable oil", "vegetable oil", "vegetable oil")]
    [InlineData("Vegetable oil", "vegetable oil", "олио")] // only the English name meets the own food
    [InlineData("Олио", "vegetable oil", "олио")]
    public async Task A_users_own_food_named_as_unspecified_oil_still_matches_itself(string ownName, string nameEn, string nameOriginal)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var own = await s.Foods.CreateManualAsync(ownName, null, new Per100g(884, 0, 0, 100, 0, 11), null, share: false, default);
        var item = new ParsedFoodItem(nameEn, nameOriginal, 20, FoodState.NotApplicable, null, null, new Per100g(884, 0, 0, 100));

        var row = (await s.Matcher.ResolveAsync(nameOriginal, [item], default)).Single();

        row.FoodItemId.Should().Be(own.Id);
        row.Own.Should().BeTrue();
        s.MatchDecider.Calls.Should().BeEmpty("the user's own food stands without asking the decider");

        // When sent as context alongside another item, the own food keeps its original NameEn.
        var banana = new ParsedFoodItem("banana", "banana", 120, FoodState.NotApplicable, null, null, new Per100g(89, 1.1m, 23, 0.3m));
        await s.Matcher.ResolveAsync($"{nameOriginal} and a banana", [item, banana], default);

        var context = s.MatchDecider.Calls.Single()[0];
        context.Candidates.Should().BeEmpty();
        context.Item.NameEn.Should().Be(nameEn);
    }

    [Fact]
    public async Task A_usual_food_for_unspecified_oil_keeps_its_original_name_when_sent_as_context()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var olive = (await s.Foods.SearchAsync("olive oil", 5, 0.5, default)).First(f => f.Name.Contains("olive", StringComparison.OrdinalIgnoreCase));
        await s.Repeat.RememberAsync([("oil", olive.Id)], default);
        var oil = new ParsedFoodItem("vegetable oil", "oil", 15, FoodState.NotApplicable, null, null, new Per100g(884, 0, 0, 100));
        var banana = new ParsedFoodItem("banana", "banana", 120, FoodState.NotApplicable, null, null, new Per100g(89, 1.1m, 23, 0.3m));

        var rows = await s.Matcher.ResolveAsync("1 tbsp oil and a banana", [oil, banana], default);

        rows[0].FoodItemId.Should().Be(olive.Id);
        rows[0].Usual.Should().BeTrue();
        var context = s.MatchDecider.Calls.Single()[0];
        context.Candidates.Should().BeEmpty();
        context.Item.NameEn.Should().Be("vegetable oil");
    }
}
