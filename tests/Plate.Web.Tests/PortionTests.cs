using System.Data.Common;
using System.Text.Json.Nodes;
using FluentAssertions;
using Plate.Core.Nutrition;
using Plate.Web.Data;
using Plate.Web.Features.Food;
using Plate.Web.Integrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Internal;

namespace Plate.Web.Tests;

/// <summary>
/// The amount a person gave reaches the matched food (SPEC 6.1 step 4): a count of pieces times the food's piece
/// weight, an explicit weight as written, and a fraction of a pack from the pack's weight. Run through the live
/// parser's response reader and the real matcher, and through the fallback parser.
/// </summary>
public class PortionTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string LidlPastry = "Закуска със сирене и лютеница, Пекарна Лидл";

    /// <summary>One item as the live parser returns it, read by its own response reader.</summary>
    private static ParsedFoodItem Live(string nameEn, string nameOriginal, decimal grams, bool amountGiven, bool gramsStated, decimal? count, string? countUnit, string? assumption = null)
    {
        var item = new JsonObject
        {
            ["nameEn"] = nameEn, ["nameOriginal"] = nameOriginal, ["grams"] = grams, ["amountGiven"] = amountGiven,
            ["gramsStated"] = gramsStated, ["count"] = count, ["countUnit"] = countUnit,
            ["state"] = "na", ["preparation"] = null, ["assumption"] = assumption,
            ["kcalPer100g"] = 280, ["proteinPer100g"] = 9, ["carbsPer100g"] = 30, ["fatPer100g"] = 13, ["fiberPer100g"] = null, ["saturatedFatPer100g"] = null,
        };
        var result = OpenRouterFoodParser.Read(JsonNode.Parse(StubOpenRouter.Completion(new JsonObject { ["items"] = new JsonArray(item) }.ToJsonString())), "openai/test");
        result.Error.Should().BeNull();
        return result.Items.Single();
    }

    [Fact]
    public async Task Two_Lidl_pastries_are_two_pieces_of_the_catalogue_weight()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var lidl = await s.Db.FoodItems.SingleAsync(f => f.NameBg == LidlPastry);
        var text = "Две закуски с лютеница и сирене от Лидл";
        var parsed = Live("savoury pastry with white cheese and lyutenitsa, Lidl", "закуски с лютеница и сирене от Лидл", 150, true, false, 2, "piece",
            "Приех около 75 г на закуска.");

        var row = (await s.Matcher.ResolveAsync(text, [parsed], default)).Single();

        row.FoodItemId.Should().Be(lidl.Id);
        row.Grams.Should().Be(180, "two pieces of 90 g");
        Math.Round(row.Grams * row.Per100.Kcal / 100).Should().Be(419);
        row.Notes.Select(n => n.ToString()).Should().Contain("2 × a piece of 90 g")
            .And.Contain("These values are estimated from the recipe, not read from a label.", "the catalogue's values for it are a recipe estimate")
            .And.NotContain("Приех около 75 г на закуска.", "the parser's guess no longer applies");
        row.Count.Should().Be(new CountedAmount(2, CountUnit.Piece), "kept so the grams can follow another food picked for the row");
    }

    [Fact]
    public void An_approximate_weight_without_a_count_is_a_stated_weight()
    {
        // Run 24: "около 200г басмати ориз" came back with gramsStated false, so no cooked-or-dry question.
        Live("basmati rice", "басмати ориз", 200, true, false, null, null).GramsStated.Should().BeTrue();
        Live("pastry", "закуска", 150, false, false, 1, "piece").GramsStated.Should().BeFalse("no amount given");
        Live("pastries", "закуски", 150, true, false, 2, "piece").GramsStated.Should().BeFalse("a count is not a weight");
    }

    [Fact]
    public async Task An_explicit_total_weight_wins_over_the_count()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var parsed = Live("savoury pastry with white cheese and lyutenitsa, Lidl", "pastries with white cheese and lyutenitsa from Lidl", 165, true, true, 2, "piece");

        var row = (await s.Matcher.ResolveAsync("Two of those Lidl pastries with white cheese and lyutenitsa, 165 g total", [parsed], default)).Single();

        row.Grams.Should().Be(165);
    }

    /// <summary>A shared packaged food as a barcode lookup caches it.</summary>
    private static Task<Core.Domain.FoodItem> ProductAsync(UserScope s, string name, decimal? serving, decimal? piece, decimal? pack) =>
        s.Foods.CacheAsync(new ProductInfo("", name, null, new Per100g(480, 6, 68, 20), serving, PieceGrams: piece, PackGrams: pack), default);

    [Fact]
    public async Task Two_biscuits_from_a_two_biscuit_serving_are_one_serving()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var tag = Guid.NewGuid().ToString("N")[..6];
        var biscuits = await ProductAsync(s, $"Kwizzle biscuits {tag}", serving: 30, piece: 15, pack: 200);

        var bg = (await s.Matcher.ResolveAsync($"Две бисквити Kwizzle {tag}", [Live($"Kwizzle biscuits {tag}", $"бисквити Kwizzle {tag}", 25, true, false, 2, "piece")], default)).Single();
        var en = (await s.Matcher.ResolveAsync($"two Kwizzle biscuits {tag}", [Live($"Kwizzle biscuits {tag}", $"Kwizzle biscuits {tag}", 25, true, false, 2, "piece")], default)).Single();

        bg.FoodItemId.Should().Be(biscuits.Id);
        bg.Grams.Should().Be(30, "the label's serving is two biscuits of 15 g");
        en.Grams.Should().Be(30);
        (await s.ParseRuns.ParseAsync($"2 Kwizzle biscuits {tag}", default)).Items.Single().Grams.Should().Be(30, "the fallback parser too");
    }

    [Fact]
    public async Task Half_a_tub_uses_a_known_pack_and_otherwise_leaves_the_grams_to_check()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var tag = Guid.NewGuid().ToString("N")[..6];
        await ProductAsync(s, $"Jogurtix Vereya {tag}", serving: 125, piece: null, pack: 400);
        await ProductAsync(s, $"Jogurtix Elena {tag}", serving: 125, piece: null, pack: null);

        var known = (await s.Matcher.ResolveAsync($"Половин кофичка кисело мляко Jogurtix Vereya {tag}",
            [Live($"Jogurtix Vereya {tag}", $"кисело мляко Jogurtix Vereya {tag}", 150, true, false, 0.5m, "pack")], default)).Single();
        var unknown = (await s.Matcher.ResolveAsync($"half a tub of Jogurtix Elena {tag}",
            [Live($"Jogurtix Elena {tag}", $"Jogurtix Elena {tag}", 150, true, false, 0.5m, "pack")], default)).Single();

        known.Grams.Should().Be(200);
        known.Notes.Select(n => n.ToString()).Should().Contain("0.5 × a pack of 400 g");
        unknown.Grams.Should().Be(150, "the usual serving is not the tub, so the parser's estimate stays for the user to edit");
        unknown.Notes.Select(n => n.Format).Should().Contain(Portions.NoPackNote);
    }

    [Theory]
    [InlineData("boiled eggs", "варени яйца", 3, 150)] // matched an egg yolk before everyday-foods.csv named them
    [InlineData("fried eggs", "яйца на очи", 2, 92)]
    [InlineData("apple", "ябълка", 1, 182)]
    [InlineData("tomatoes", "домати", 2, 246)]
    public async Task Common_foods_are_counted_in_pieces(string en, string bg, int count, int grams)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        var row = (await s.Matcher.ResolveAsync($"{count} {bg}", [Live(en, bg, 77, true, false, count, "piece")], default)).Single();

        row.Grams.Should().Be(grams, "the count times the piece weight in portion-weights.csv, not the parser's guess");
    }

    [Fact]
    public async Task Without_an_amount_the_usual_amount_still_wins()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var tag = Guid.NewGuid().ToString("N")[..6];
        var biscuits = await ProductAsync(s, $"Kwizzle biscuits {tag}", serving: 30, piece: 15, pack: 200);
        s.Db.FoodLog.Add(new Core.Domain.FoodLogEntry
        {
            UserId = s.UserId, Date = DateOnly.FromDateTime(DateTime.UtcNow), Meal = Core.Domain.Meal.Snack, Description = "biscuits", Grams = 45,
            FoodItemId = biscuits.Id, CreatedAt = DateTimeOffset.UtcNow, Source = Core.Domain.EntrySource.Ai,
        });
        await s.Db.SaveChangesAsync();

        var row = (await s.Matcher.ResolveAsync($"a Kwizzle biscuit {tag}", [Live($"Kwizzle biscuits {tag}", $"Kwizzle biscuit {tag}", 12, false, false, 1, "piece")], default)).Single();

        row.Grams.Should().Be(45);
        row.AmountGuessed.Should().BeFalse("the account's own usual amount replaces the guess");
        row.Notes.Select(n => n.Format).Should().Contain("Your usual amount, {0} g").And.NotContain(Portions.PieceNote);
    }

    [Fact]
    public async Task Amount_guessed_marks_missing_and_unweighed_amounts_only()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var tag = Guid.NewGuid().ToString("N")[..6];
        await ProductAsync(s, $"Kwizzle cake {tag}", serving: null, piece: 60, pack: null);
        await ProductAsync(s, $"Kwizzle tart {tag}", serving: null, piece: null, pack: null);

        var stated = (await s.Matcher.ResolveAsync($"150g Kwizzle cake {tag}", [Live($"Kwizzle cake {tag}", $"Kwizzle cake {tag}", 150, true, true, null, null)], default)).Single();
        var knownCount = (await s.Matcher.ResolveAsync($"2 Kwizzle cake {tag}", [Live($"Kwizzle cake {tag}", $"Kwizzle cake {tag}", 100, true, false, 2, "piece")], default)).Single();
        var unknownCount = (await s.Matcher.ResolveAsync($"2 Kwizzle tart {tag}", [Live($"Kwizzle tart {tag}", $"Kwizzle tart {tag}", 100, true, false, 2, "piece")], default)).Single();
        var omitted = (await s.Matcher.ResolveAsync($"Kwizzle cake {tag}", [Live($"Kwizzle cake {tag}", $"Kwizzle cake {tag}", 60, false, false, 1, "piece")], default)).Single();
        var estimate = (await s.Matcher.ResolveAsync("zzqx mystery cake", [Live("zzqx mystery cake", "zzqx mystery cake", 90, false, false, 1, "piece", "Estimated 90 g.")], default)).Single();

        stated.AmountGuessed.Should().BeFalse();
        knownCount.AmountGuessed.Should().BeFalse("two pieces times the known 60 g piece weight");
        unknownCount.AmountGuessed.Should().BeTrue("no piece weight on file, so the parser guessed");
        omitted.AmountGuessed.Should().BeTrue("the user wrote no amount");
        estimate.AmountGuessed.Should().BeTrue("an estimate without stated grams uses the parser's guess");
    }

    [Fact]
    public void The_count_is_stored_with_the_parsed_item_and_older_runs_still_read()
    {
        // ParseRun.Parsed and the exported cases keep parsed items as JSON: these names must not change.
        var item = new ParsedFoodItem("yogurt", "кисело мляко", 150, FoodState.NotApplicable, null, null, new Per100g(62, 3.3m, 4.2m, 3.6m), 0.5m, true, CountUnit.Pack);
        Plate.Web.Features.Feedback.FeedbackJson.Write(item).Should().Be(
            """{"nameEn":"yogurt","nameOriginal":"кисело мляко","grams":150,"state":"NotApplicable","estimated":{"kcal":62,"protein":3.3,"carbs":4.2,"fat":3.6},"units":0.5,"amountGiven":true,"countOf":"Pack","gramsStated":false,"liquid":false}""");

        var old = Plate.Web.Features.Feedback.FeedbackJson.Read<ParsedFoodItem>(
            """{"nameEn":"eggs","nameOriginal":"2 eggs","grams":200,"state":"NotApplicable","estimated":{"kcal":100,"protein":5,"carbs":15,"fat":3},"units":2,"amountGiven":true}""")!;
        old.CountOf.Should().BeNull();
        old.GramsStated.Should().BeFalse();
        old.Liquid.Should().BeFalse("runs from before the flag were read as solid");
        Portions.For(old, new UnitWeights(Piece: 55, null, null)).Grams.Should().Be(110, "a count stored without its unit is pieces");
    }

    [Fact]
    public async Task The_count_is_kept_with_the_stored_review_rows()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var outcome = await s.ParseRuns.ParseAsync("две закуски със сирене с лютеница от лидл", default);
        var run = await s.Db.ParseRuns.SingleAsync(r => r.Id == outcome.RunId);

        run.Resolved.Should().Contain("\"count\":{\"units\":2,\"of\":\"Piece\"}", "the review page is drawn again from these rows");
        Plate.Web.Features.Feedback.FeedbackJson.Read<List<Plate.Web.Features.Feedback.ResolvedRow>>(run.Resolved)!.Single().Count
            .Should().Be(new CountedAmount(2, CountUnit.Piece));
        var lidl = await s.Db.FoodItems.SingleAsync(f => f.NameBg == LidlPastry);
        (outcome.Items.Single().FoodItemId, outcome.Items.Single().Grams).Should().Be((lidl.Id, 180));
    }

    private static ParsedFoodItem Rice(string original, string state) =>
        Live("basmati rice", original, 200, true, true, null, null) with { State = state == "cooked" ? FoodState.Cooked : FoodState.Raw };

    [Fact]
    public async Task Weighed_basmati_read_as_cooked_starts_on_cooked_rice_and_offers_the_dry_product()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        var row = (await s.Matcher.ResolveAsync("около 200г басмати ориз", [Rice("басмати ориз", "cooked")], default)).Single();

        row.Per100.Kcal.Should().BeLessThan(200, "the parser reads the weight as cooked");
        row.Choice.Should().NotBeNull();
        row.Choice!.Current.Should().Be(FoodState.Cooked);
        row.Choice.Other.State.Should().Be(FoodState.Raw);
        row.Choice.Other.Per100.Kcal.Should().BeGreaterThan(300, "the dry basmati the ranking found is one tap away");
        row.Notes.Select(n => n.Format).Should().Contain("Counted as weighed after cooking.");
    }

    [Fact]
    public async Task Rice_the_English_name_calls_dry_is_not_asked_about()
    {
        // QA 2026-11-24 L1: "ориз басмати 80г сух" came back as "ориз басмати" / "basmati rice, dry".
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        var row = (await s.Matcher.ResolveAsync("ориз басмати 80г сух", [Rice("ориз басмати", "raw") with { NameEn = "basmati rice, dry", Grams = 80 }], default)).Single();

        row.Per100.Kcal.Should().BeGreaterThan(300);
        row.Choice.Should().BeNull("the user said dry");
    }

    [Fact]
    public async Task Weighed_oats_are_asked_about_with_USDAs_cooked_oats()
    {
        // QA 2026-11-24 L2: USDA files cooked oats as "Cereals, oats, ...", which the counterpart search never took.
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var oats = Live("oats", "oats", 60, true, true, null, null) with { State = FoodState.Raw };

        var row = (await s.Matcher.ResolveAsync("oats 60g", [oats], default)).Single();

        row.Choice.Should().NotBeNull();
        row.Choice!.Current.Should().Be(FoodState.Raw);
        row.Choice.Other.Name.Should().StartWith("Cereals, oats").And.Contain("cooked");
    }

    private static ParsedFoodItem Chicken(string nameEn, string original, decimal grams, FoodState state, string? preparation = null) =>
        Live(nameEn, original, grams, true, true, null, null) with { State = state, Preparation = preparation };

    [Fact]
    public async Task Grilled_chicken_breast_is_plain_roasted_breast_and_asks_when_it_was_weighed()
    {
        // QA 2026-11-24 M7: "chicken breast 200g grilled" became a rotisserie row (and, on this seed, a deli roll),
        // and nothing asked whether the 200 g was weighed raw or cooked.
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        var row = (await s.Matcher.ResolveAsync("chicken breast 200g grilled", [Chicken("chicken breast, grilled", "chicken breast", 200, FoodState.Cooked, "grilled")], default)).Single();

        row.MatchedName.Should().Be("Chicken, broilers or fryers, breast, meat only, cooked, roasted");
        row.Per100.Kcal.Should().Be(165);
        row.Choice.Should().NotBeNull();
        row.Choice!.Current.Should().Be(FoodState.Cooked);
        row.Choice.Other.State.Should().Be(FoodState.Raw);
        row.Choice.Other.Name.Should().Contain("skinless").And.Contain("raw");
    }

    [Theory]
    [InlineData("chicken breast", "пилешко филе", "breast, meat only, cooked, roasted")]
    [InlineData("chicken thigh", "пилешко бутче", "thigh, meat only, cooked, roasted")]
    [InlineData("turkey breast", "пуешко филе", "breast, meat only, cooked, roasted")]
    public async Task A_weighed_poultry_cut_read_as_raw_offers_the_plain_cooked_cut(string nameEn, string original, string cooked)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        var row = (await s.Matcher.ResolveAsync(original + " 150г", [Chicken(nameEn, original, 150, FoodState.Raw)], default)).Single();

        row.Choice.Should().NotBeNull();
        row.Choice!.Current.Should().Be(FoodState.Raw, "meat is read as weighed raw unless the text says otherwise");
        row.Choice.Other.Name.Should().Contain(cooked);
    }

    [Fact]
    public async Task Weighed_ground_beef_offers_the_matching_lean_percent_cooked_counterpart()
    {
        // Feedback #14/#15 (run 56): "100g ground beef" matched raw 80/20 with no raw/cooked toggle.
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        var beef80 = (await s.Matcher.ResolveAsync("100g ground beef", [Chicken("ground beef, 80/20", "ground beef", 100, FoodState.Raw)], default)).Single();
        beef80.Choice.Should().NotBeNull();
        beef80.Choice!.Current.Should().Be(FoodState.Raw);
        beef80.Choice.Other.State.Should().Be(FoodState.Cooked);
        beef80.Choice.Other.Name.Should().Contain("80% lean").And.Contain("crumbles");
        beef80.Choice.Other.Per100.Protein.Should().BeGreaterThan(25);

        var beef93 = (await s.Matcher.ResolveAsync("150g 93/7 ground beef", [Chicken("ground beef, 93/7", "93/7 ground beef", 150, FoodState.Raw)], default)).Single();
        beef93.Choice.Should().NotBeNull();
        beef93.Choice!.Current.Should().Be(FoodState.Raw);
        beef93.Choice.Other.Name.Should().Contain("93% lean").And.Contain("crumbles");

        var cooked = (await s.Matcher.ResolveAsync("100g cooked ground beef", [Chicken("ground beef, 80/20, cooked", "cooked ground beef", 100, FoodState.Cooked, "cooked")], default)).Single();
        cooked.Choice.Should().NotBeNull();
        cooked.Choice!.Current.Should().Be(FoodState.Cooked);
        cooked.Choice.Other.State.Should().Be(FoodState.Raw);
        cooked.Choice.Other.Name.Should().Contain("80% lean").And.Contain("raw");
    }

    [Theory]
    [InlineData("ground pork", "свинска кайма", "Pork, fresh, ground, cooked")]
    [InlineData("ground turkey", "пуешка кайма", "Turkey, Ground, cooked")]
    [InlineData("ground chicken", "пилешка кайма", "Chicken, ground, crumbles, cooked, pan-browned")]
    public async Task Weighed_ground_meats_read_as_raw_offer_the_plain_cooked_counterpart(string nameEn, string original, string cooked)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        var row = (await s.Matcher.ResolveAsync(original + " 150г", [Chicken(nameEn, original, 150, FoodState.Raw)], default)).Single();

        row.Choice.Should().NotBeNull();
        row.Choice!.Current.Should().Be(FoodState.Raw);
        row.Choice.Other.State.Should().Be(FoodState.Cooked);
        row.Choice.Other.Name.Should().Be(cooked);
    }

    [Fact]
    public async Task Meat_the_user_called_raw_or_deli_meat_is_not_asked_about()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        var raw = (await s.Matcher.ResolveAsync("пилешко филе сурово 150г", [Chicken("chicken breast, raw", "пилешко филе сурово", 150, FoodState.Raw)], default)).Single();
        var rawBeef = (await s.Matcher.ResolveAsync("raw ground beef 100g", [Chicken("ground beef, 80/20", "raw ground beef", 100, FoodState.Raw)], default)).Single();
        var smoked = (await s.Matcher.ResolveAsync("пушено пилешко филе 50г", [Chicken("smoked chicken breast", "пушено пилешко филе", 50, FoodState.Cooked)], default)).Single();
        var patty = (await s.Matcher.ResolveAsync("ground beef patty 150g", [Chicken("ground beef patty", "ground beef patty", 150, FoodState.Cooked)], default)).Single();

        raw.Choice.Should().BeNull("the text says raw");
        rawBeef.Choice.Should().BeNull("the text says raw");
        smoked.Choice.Should().BeNull("smoked deli chicken is eaten as it is");
        patty.Choice.Should().BeNull("a burger patty is not plain ground meat");
    }

    [Fact]
    public async Task A_food_made_from_the_staple_gets_no_question()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var bar = await s.Db.FoodItems.FirstAsync(f => f.Name.StartsWith("Snacks, crisped rice bar"));
        s.MatchDecider.Answer = q => StubMatchDecider.First(q, bar.Id, 0.99m);

        var row = (await s.Matcher.ResolveAsync("200 g basmati rice", [Rice("basmati rice", "cooked") with { NameOriginal = "basmati rice" }], default)).Single();

        row.FoodItemId.Should().Be(bar.Id);
        row.Choice.Should().BeNull("a rice bar is not cooked or dry rice");
    }

    [Fact]
    public async Task A_state_the_user_wrote_or_an_own_food_is_not_questioned()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var stated = (await s.Matcher.ResolveAsync("200 г сварен басмати ориз", [Rice("сварен басмати ориз", "cooked")], default)).Single();
        stated.Per100.Kcal.Should().BeLessThan(200, "explicitly cooked basmati rice must not stay on a 357 kcal dry product");
        stated.Choice.Should().BeNull("the text says cooked");

        // Feedback #11 (run 24): "около 200г басмати ориз сготвен" parsed with Preparation = "сготвен" and NameOriginal = "басмати ориз".
        var cookedBasmati = Rice("басмати ориз", "cooked") with { NameEn = "basmati rice, cooked", Preparation = "сготвен" };
        var cooked = (await s.Matcher.ResolveAsync("около 200г басмати ориз сготвен", [cookedBasmati], default)).Single();
        cooked.Per100.Kcal.Should().BeLessThan(200, "explicitly stated 'сготвен' must resolve to cooked rice, not dry basmati");
        cooked.State.Should().Be(FoodState.Cooked);
        cooked.Choice.Should().BeNull("the user already stated cooked");

        var tag = Guid.NewGuid().ToString("N")[..6];
        s.Db.FoodItems.Add(new Core.Domain.FoodItem { Name = $"My basmati rice {tag}", OwnerUserId = s.UserId, KcalPer100g = 355, ProteinPer100g = 7, CarbsPer100g = 78, FatPer100g = 1, Source = Core.Domain.FoodSource.Manual });
        await s.Db.SaveChangesAsync();
        var own = (await s.Matcher.ResolveAsync($"200 g my basmati rice {tag}", [Rice($"my basmati rice {tag}", "cooked") with { NameEn = $"my basmati rice {tag}" }], default)).Single();
        own.Per100.Kcal.Should().Be(355, "the account's own food stands");
        own.Choice!.Other.State.Should().Be(FoodState.Cooked, "but cooked rice is offered");
    }

    [Fact]
    public async Task Unweighed_cooked_meat_replaces_a_raw_match_without_asking_when_it_was_weighed()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var rawRef = new Core.Domain.FoodItem
        {
            Name = "Beef, ground, raw", NameBg = "Телешка кайма", Source = Core.Domain.FoodSource.Reference,
            KcalPer100g = 332, ProteinPer100g = 14, CarbsPer100g = 0, FatPer100g = 30,
        };
        s.Db.FoodItems.Add(rawRef);
        await s.Db.SaveChangesAsync();

        var unweighed = Live("ground beef, baked", "телешка кайма", 150, false, false, null, null) with
        {
            State = FoodState.Cooked, Preparation = "изпечена",
        };
        s.MatchDecider.Answer = q => StubMatchDecider.First(q, rawRef.Id, 0.6m);

        var row = (await s.Matcher.ResolveAsync("Изпечена телешка кайма", [unweighed], default)).Single();

        row.State.Should().Be(FoodState.Cooked);
        (row.MatchedNameEn ?? row.MatchedName).Should().Be("Beef, ground, unspecified fat content, cooked");
        row.Choice.Should().BeNull("no weight was stated, so there is no raw-or-cooked weigh-in question");

        var weighed = unweighed with { Grams = 200, AmountGiven = true, GramsStated = true };
        var weighedRow = (await s.Matcher.ResolveAsync("200 г изпечена телешка кайма", [weighed], default)).Single();

        weighedRow.State.Should().Be(FoodState.Cooked);
        weighedRow.Choice.Should().NotBeNull("a stated weight on cooked meat still asks when it was weighed");
        weighedRow.Choice!.Other.State.Should().Be(FoodState.Raw);
    }

    private sealed class CounterpartQueryCounter : DbCommandInterceptor
    {
        public List<string> Queries { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken ct = default)
        {
            if (command.CommandText.Contains("\"FoodItems\"", StringComparison.Ordinal))
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (DbParameter parameter in command.Parameters)
                {
                    if (parameter.Value is string value && seen.Add(value))
                    {
                        Queries.Add(value);
                    }
                }
            }

            return base.ReaderExecutingAsync(command, eventData, result, ct);
        }

        public int Count(string query) => Queries.Count(q => string.Equals(q, query, StringComparison.Ordinal));
    }

    private sealed class CacheClock : ISystemClock
    {
        public DateTimeOffset UtcNow { get; set; } = DateTimeOffset.UnixEpoch;
    }

    [Fact]
    public async Task Repeated_counterpart_lookups_hit_the_cache_instead_of_repeating_searches()
    {
        var userId = await fixture.CreateUserAsync();
        var counter = new CounterpartQueryCounter();
        await using var db = fixture.CreateContext(userId, interceptors: counter);
        var foods = new FoodItemService(db, new FixedCurrentUser(userId), new FakeFoodDatabase());
        using var cache = new MemoryCache(new MemoryCacheOptions());

        // Use a fresh FoodMatcher per resolve to mirror separate scoped HTTP requests sharing one IMemoryCache.
        var riceFirst = (await new FoodMatcher(foods, new StubMatchDecider(), cache: cache)
            .ResolveAsync("200 г басмати ориз", [Rice("басмати ориз", "cooked")], default)).Single();
        counter.Count("rice").Should().Be(1, "the first staple counterpart lookup searches the database");

        var riceSecond = (await new FoodMatcher(foods, new StubMatchDecider(), cache: cache)
            .ResolveAsync("200 г басмати ориз", [Rice("басмати ориз", "cooked")], default)).Single();
        riceSecond.FoodItemId.Should().Be(riceFirst.FoodItemId);
        riceSecond.Choice.Should().Be(riceFirst.Choice);
        counter.Count("rice").Should().Be(1, "the repeated staple counterpart lookup comes from IMemoryCache");

        var chickenFirst = (await new FoodMatcher(foods, new StubMatchDecider(), cache: cache)
            .ResolveAsync("пилешко филе 150г", [Chicken("chicken breast", "пилешко филе", 150, FoodState.Raw)], default)).Single();
        const string cookedBreastQuery = "chicken breast, meat only, cooked, roasted";
        counter.Count(cookedBreastQuery).Should().Be(1, "the first meat counterpart lookup searches the database");

        var chickenSecond = (await new FoodMatcher(foods, new StubMatchDecider(), cache: cache)
            .ResolveAsync("пилешко филе 150г", [Chicken("chicken breast", "пилешко филе", 150, FoodState.Raw)], default)).Single();
        chickenSecond.Choice.Should().Be(chickenFirst.Choice);
        counter.Count(cookedBreastQuery).Should().Be(1, "the repeated meat counterpart lookup comes from IMemoryCache");
    }

    [Fact]
    public async Task Counterpart_caches_are_isolated_per_memory_cache_and_expire()
    {
        var userId = await fixture.CreateUserAsync();
        var counter = new CounterpartQueryCounter();
        await using var db = fixture.CreateContext(userId, interceptors: counter);
        var foods = new FoodItemService(db, new FixedCurrentUser(userId), new FakeFoodDatabase());
        var clock = new CacheClock();
        using var cacheA = new MemoryCache(new MemoryCacheOptions { Clock = clock });
        using var cacheB = new MemoryCache(new MemoryCacheOptions { Clock = clock });
        const string cookedBreastQuery = "chicken breast, meat only, cooked, roasted";

        await new FoodMatcher(foods, new StubMatchDecider(), cache: cacheA)
            .ResolveAsync("пилешко филе 150г", [Chicken("chicken breast", "пилешко филе", 150, FoodState.Raw)], default);
        counter.Count(cookedBreastQuery).Should().Be(1);

        // A separate IMemoryCache instance does not share state with cacheA.
        await new FoodMatcher(foods, new StubMatchDecider(), cache: cacheB)
            .ResolveAsync("пилешко филе 150г", [Chicken("chicken breast", "пилешко филе", 150, FoodState.Raw)], default);
        counter.Count(cookedBreastQuery).Should().Be(2);

        // Inside an open transaction, cacheA is bypassed so uncommitted food changes are never hidden or leaked.
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            await new FoodMatcher(foods, new StubMatchDecider(), cache: cacheA)
                .ResolveAsync("пилешко филе 150г", [Chicken("chicken breast", "пилешко филе", 150, FoodState.Raw)], default);
            await tx.RollbackAsync();
        }
        counter.Count(cookedBreastQuery).Should().Be(3);

        // Still cached in cacheA before the 5-minute TTL expires.
        await new FoodMatcher(foods, new StubMatchDecider(), cache: cacheA)
            .ResolveAsync("пилешко филе 150г", [Chicken("chicken breast", "пилешко филе", 150, FoodState.Raw)], default);
        counter.Count(cookedBreastQuery).Should().Be(3);

        // Once the 5-minute TTL expires, cacheA refreshes from the database.
        clock.UtcNow += TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1);
        await new FoodMatcher(foods, new StubMatchDecider(), cache: cacheA)
            .ResolveAsync("пилешко филе 150г", [Chicken("chicken breast", "пилешко филе", 150, FoodState.Raw)], default);
        counter.Count(cookedBreastQuery).Should().Be(4);
    }
}
