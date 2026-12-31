using System.Net;
using FluentAssertions;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Web.Features.Food;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Plate.Web.Tests;

public class FoodMatchingTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static ParsedFoodItem Parsed(string name, decimal grams, FoodState state) =>
        new(name, name, grams, state, null, null, new Per100g(999, 0, 0, 0));

    /// <summary>Rank's pick for raw chicken breast, and the matcher's shortlist for it.</summary>
    private static async Task<(int RankPick, IReadOnlyList<MatchCandidate> Shortlist)> ChickenAsync(UserScope s)
    {
        var rank = (await s.Matcher.ResolveAsync("200g chicken breast", [Parsed("chicken breast", 200, FoodState.Raw)], default)).Single();
        return (rank.FoodItemId!.Value, s.MatchDecider.Calls.Single()[0].Candidates);
    }

    [Theory]
    [InlineData("bubble tea", "bubble tea")]
    [InlineData("falafel wrap", "falafel wrap")]
    public async Task Ranking_declines_a_spelling_collision_or_partial_dish(string english, string original)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Enabled = false;
        var item = Parsed(english, 150, FoodState.NotApplicable) with { NameOriginal = original };
        var ranking = new List<RankingInspection>();

        var row = (await s.Matcher.ResolveAsync(original, [item], default, inspectRanking: ranking)).Single();

        ranking.Single().Pool.Should().NotBeEmpty();
        row.FoodItemId.Should().BeNull();
        row.Per100.Should().Be(item.Estimated);
        row.Confidence.Should().Be(Confidence.Low);
        ranking.Single().Reason.Should().Contain("identity");
    }

    [Fact]
    public async Task Disabling_the_matcher_keeps_the_ranking_and_skips_model_questions()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var (rankPick, _) = await ChickenAsync(s);
        s.MatchDecider.Calls.Clear();
        s.MatchDecider.Enabled = false;
        var trace = new List<MatchTrace>();
        var row = (await s.Matcher.ResolveAsync("200g chicken breast", [Parsed("chicken breast", 200, FoodState.Raw)], default, trace)).Single();
        row.FoodItemId.Should().Be(rankPick);
        trace.Single().Top.First().Id.Should().Be(rankPick);
        trace.Single().Asked.Should().BeFalse();
        s.MatchDecider.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task A_models_pick_replaces_ranks_top_choice()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var (rankPick, shortlist) = await ChickenAsync(s);
        var other = shortlist.First(c => c.Id != rankPick);
        s.MatchDecider.Answer = q => StubMatchDecider.First(q, other.Id, 0.97m);

        var item = (await s.Matcher.ResolveAsync("200g chicken breast", [Parsed("chicken breast", 200, FoodState.Raw)], default)).Single();

        item.FoodItemId.Should().Be(other.Id);
        item.Per100.Should().Be(other.Per100);
        item.Confidence.Should().Be(Confidence.High);
        item.MatchModel.Should().Be(StubMatchDecider.Model);
        s.MatchDecider.LastText.Should().Be("200g chicken breast");
        var closest = FoodMatcher.Shortlist(await s.Foods.SearchAsync("chicken breast", 50, 0.3, default)).Select(c => c.Id).Where(id => id != rankPick).ToList();
        shortlist[0].Id.Should().Be(rankPick, "the everyday food leads");
        shortlist.Skip(1).Select(c => c.Id).Where(closest.Contains).Should().Equal(closest.Where(id => shortlist.Any(c => c.Id == id)), "then the plain trigram matches, in that order");
        shortlist.Count(c => closest.Contains(c.Id)).Should().BeGreaterThanOrEqualTo(38, "only the last places go to the ranking's best foods");
        shortlist.Should().HaveCountLessThanOrEqualTo(50);
    }

    [Fact]
    public async Task The_users_own_food_at_the_top_of_the_ranking_stands()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var own = await s.Foods.CreateManualAsync("Chicken breast", null, new Per100g(110, 23, 0, 1.5m), null, share: false, default);
        var ranked = (await s.Matcher.ResolveAsync("200g chicken breast", [Parsed("chicken breast", 200, FoodState.Raw)], default)).Single();
        ranked.FoodItemId.Should().Be(own.Id, "precondition: Rank puts the user's own food first");
        s.MatchDecider.Calls.Clear();
        s.MatchDecider.Answer = q => new MatchDecisions([new MatchDecision(null, 0.99m), new MatchDecision(q[1].Candidates[0].Id, 0.97m)], StubMatchDecider.Model);

        var items = await s.Matcher.ResolveAsync("200g chicken breast and a banana", [Parsed("chicken breast", 200, FoodState.Raw), Parsed("banana", 120, FoodState.NotApplicable)], default);

        items[0].FoodItemId.Should().Be(own.Id);
        items[0].MatchModel.Should().BeNull("Rank decided");
        s.MatchDecider.Calls.Single()[0].Candidates.Should().BeEmpty("the own food's item is context only, not a question");
        items[1].MatchModel.Should().Be(StubMatchDecider.Model);
    }

    [Fact]
    public async Task Picks_below_the_high_cut_are_medium()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var (rankPick, _) = await ChickenAsync(s);
        s.MatchDecider.Answer = q => StubMatchDecider.First(q, rankPick, 0.6m);

        (await s.Matcher.ResolveAsync("chicken", [Parsed("chicken breast", 200, FoodState.Raw)], default)).Single().Confidence.Should().Be(Confidence.Medium);

        s.MatchDecider.Answer = q => StubMatchDecider.First(q, rankPick, 0.78m);
        (await s.Matcher.ResolveAsync("chicken", [Parsed("chicken breast", 200, FoodState.Raw)], default)).Single().Confidence.Should().Be(Confidence.High);
    }

    [Fact]
    public async Task A_confident_none_uses_the_ai_estimate()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Answer = q => StubMatchDecider.First(q, null, 0.95m);

        var item = (await s.Matcher.ResolveAsync("halloumi", [new ParsedFoodItem("chicken breast", "chicken breast", 100, FoodState.Raw, null, null, new Per100g(320, 21, 2, 25))], default)).Single();

        item.FoodItemId.Should().BeNull();
        item.Confidence.Should().Be(Confidence.Low);
        item.Per100.Should().Be(new Per100g(320, 21, 2, 25));
        item.Notes.Should().Contain(n => n.Format.Contains("No database match"));
        item.MatchModel.Should().Be(StubMatchDecider.Model);
    }

    [Fact]
    public async Task An_unsure_none_falls_back_to_rank()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var (rankPick, _) = await ChickenAsync(s);
        s.MatchDecider.Answer = q => StubMatchDecider.First(q, null, 0.5m);

        var item = (await s.Matcher.ResolveAsync("chicken", [Parsed("chicken breast", 200, FoodState.Raw)], default)).Single();

        item.FoodItemId.Should().Be(rankPick);
        item.Confidence.Should().NotBe(Confidence.Low);
        item.MatchModel.Should().BeNull("Rank decided");
    }

    [Fact]
    public async Task An_unsure_none_does_not_hand_the_row_to_a_ranking_without_identity()
    {
        // Matchbench c87: three deciders said "none" for суши below 0.9, and the ranking's pears (круши) stood. Sushi is a
        // vague word now, so another food the seed lacks stands in for it.
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Answer = q => StubMatchDecider.First(q, null, 0.6m);
        var item = Parsed("sushki", 200, FoodState.NotApplicable) with { NameOriginal = "сушки" };
        var inspection = new List<RankingInspection>();

        var row = (await s.Matcher.ResolveAsync("сушки", [item], default, inspectRanking: inspection)).Single();

        row.FoodItemId.Should().BeNull();
        inspection.Single().Outcome.Should().Be("estimate: ranking: after unsure decider none, identity not supported");
    }

    [Theory]
    [InlineData(null, 0.5, "ranking: after unsure decider none")]
    [InlineData(null, 0.95, "estimate: decider none")]
    [InlineData(-1, 0.97, "decider pick")]
    public async Task The_inspection_names_the_path_that_chose_the_row(int? pick, double confidence, string outcome)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Answer = q => StubMatchDecider.First(q, pick is null ? null : q[0].Candidates[0].Id, (decimal)confidence);
        var inspection = new List<RankingInspection>();

        await s.Matcher.ResolveAsync("chicken", [Parsed("chicken breast", 200, FoodState.Raw)], default, inspectRanking: inspection);

        inspection.Single().Outcome.Should().Be(outcome);
        inspection.Single().Pool.Should().NotBeEmpty();
    }

    [Fact]
    public async Task A_pick_below_the_floor_with_a_weak_ranking_uses_the_ai_estimate()
    {
        // Feedback #8 and #9: Lidl pastries became a breakfast pizza and tea biscuits on picks at 0.22 and 0.23.
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var kiosk = new ParsedFoodItem("cheese pastry from the kiosk", "закуска от будката", 150, FoodState.NotApplicable, null, null, new Per100g(280, 9, 39, 9));
        var trace = new List<MatchTrace>();
        await s.Matcher.ResolveAsync("закуска от будката", [kiosk], default, trace);
        var top = trace.Single().Top.Should().NotBeEmpty().And.Subject.First();
        top.Score.Should().BeLessThan(FoodMatcher.UnsurePickFallbackFloor, "precondition: Rank has only a weak candidate");
        s.MatchDecider.Answer = q => StubMatchDecider.First(q, top.Id, 0.22m);

        var item = (await s.Matcher.ResolveAsync("закуска от будката", [kiosk], default)).Single();

        item.FoodItemId.Should().BeNull();
        item.Confidence.Should().Be(Confidence.Low);
        item.Per100.Should().Be(new Per100g(280, 9, 39, 9));
        item.MatchModel.Should().Be(StubMatchDecider.Model);
    }

    [Fact]
    public async Task A_pick_below_the_floor_leaves_a_strong_ranking_standing()
    {
        // Parse run 22: "лютеница" ranked five identical "Лютеница" rows at 1.70, and the decider, torn between them,
        // picked one at 0.14. An exact name match is not a guess.
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var (rankPick, shortlist) = await ChickenAsync(s);
        var trace = new List<MatchTrace>();
        await s.Matcher.ResolveAsync("200g chicken breast", [Parsed("chicken breast", 200, FoodState.Raw)], default, trace);
        trace.Single().Top.First().Score.Should().BeGreaterThanOrEqualTo(FoodMatcher.UnsurePickFallbackFloor, "precondition: Rank is sure");
        var other = shortlist.First(c => c.Id != rankPick);
        s.MatchDecider.Answer = q => StubMatchDecider.First(q, other.Id, 0.14m);

        var item = (await s.Matcher.ResolveAsync("200g chicken breast", [Parsed("chicken breast", 200, FoodState.Raw)], default)).Single();

        item.FoodItemId.Should().Be(rankPick);
        item.MatchModel.Should().BeNull("Rank decided");
    }

    [Fact]
    public async Task A_pick_at_the_floor_is_the_match()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var (rankPick, _) = await ChickenAsync(s);
        s.MatchDecider.Answer = q => StubMatchDecider.First(q, rankPick, FoodMatcher.PickFloor);

        (await s.Matcher.ResolveAsync("chicken", [Parsed("chicken breast", 200, FoodState.Raw)], default)).Single().FoodItemId.Should().Be(rankPick);
    }

    [Fact]
    public async Task An_unsure_none_with_a_weak_ranking_uses_the_ai_estimate()
    {
        // Feedback #7: a Lidl pastry became a SUBWAY steak sandwich, Rank's top pick at 0.52, after an unsure "none".
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var kiosk = new ParsedFoodItem("cheese pastry from the kiosk", "закуска от будката", 150, FoodState.NotApplicable, null, null, new Per100g(280, 9, 39, 9));
        var trace = new List<MatchTrace>();
        await s.Matcher.ResolveAsync("закуска от будката", [kiosk], default, trace);
        trace.Single().Top.Should().NotBeEmpty().And.Subject.First().Score.Should().BeLessThan(FoodMatcher.NoneFallbackFloor, "precondition: Rank has only a weak candidate");
        s.MatchDecider.Answer = q => StubMatchDecider.First(q, null, 0.3m);

        var item = (await s.Matcher.ResolveAsync("закуска от будката", [kiosk], default)).Single();

        item.FoodItemId.Should().BeNull();
        item.Confidence.Should().Be(Confidence.Low);
        item.MatchModel.Should().Be(StubMatchDecider.Model);
    }

    private static FoodMatch Food(int id, string name, string? nameBg, string? brand, decimal kcal, bool own = false) =>
        new(id, name, nameBg, brand, kcal, 2, 15, 8, null, null, null, own, false, 0.9);

    [Theory]
    [InlineData("ябълки", "Apples, raw", "Ябълка, сурова", true)]
    [InlineData("яйца", "Egg, whole, raw", "Яйце, цяло, сурово", true)]
    [InlineData("пилешки гърди", "Chicken breast", "Пилешко гърди", true)]
    [InlineData("суши", "Pears, raw", "Круши, сурови", false)]
    public void Bulgarian_identity_ignores_number_and_gender(string typed, string name, string nameBg, bool complete)
    {
        var item = Parsed("x", 100, FoodState.NotApplicable) with { NameEn = "zzz", NameOriginal = typed };
        (FoodMatcher.Identity(item, [(Food(1, name, nameBg, null, 50), 1)]) == FoodMatcher.IdentityEvidence.Complete).Should().Be(complete);
    }

    [Theory]
    [InlineData("поке бол", "Скини поке бол, Happy", "Happy", false)]
    [InlineData("дюнер", "Дюнер боул с пилешко и ориз, Аладин", "Аладин", false)]
    [InlineData("дюнер боул", "Дюнер боул с пилешко и ориз, Аладин", "Аладин", true)]
    [InlineData("дюнер аладин", "Дюнер боул с пилешко и ориз, Аладин", "Аладин", true)]
    [InlineData("пица маргарита", "Пица Маргарита, Papa Johns", "Papa Johns", true)]
    public void A_chains_dish_stands_for_a_plain_word_only_when_its_name_says_no_more(string typed, string nameBg, string chain, bool complete)
    {
        var item = Parsed("x", 100, FoodState.NotApplicable) with { NameEn = "zzz", NameOriginal = typed };
        var dish = Food(1, "Dish, " + chain, nameBg, chain, 150) with { Category = nameof(FoodCategory.Dishes) };
        (FoodMatcher.Identity(item, [(dish, 1)]) == FoodMatcher.IdentityEvidence.Complete).Should().Be(complete);
    }

    [Fact]
    public void English_identity_meets_plurals() =>
        FoodMatcher.Identity(Parsed("strawberry", 100, FoodState.NotApplicable), [(Food(1, "Strawberries, raw", null, null, 30), 1)])
            .Should().Be(FoodMatcher.IdentityEvidence.Complete);

    [Theory]
    [InlineData(0.85, true)]
    [InlineData(0.95, false)]
    public void A_partial_match_needs_a_lead_over_the_next_food(double second, bool supported)
    {
        var item = Parsed("tomato soup with basil cream", 100, FoodState.Cooked);
        var top = Food(1, "Tomato soup, basil", null, null, 80);
        var other = Food(2, "Tomato soup, plain", null, null, 55);
        FoodMatcher.Identity(item, [(top, 1), (other, second)]).Should().Be(supported
            ? FoodMatcher.IdentityEvidence.PartialWithLead : FoodMatcher.IdentityEvidence.Insufficient);
    }

    private static readonly FoodMatch[] Lyutenitsas =
    [
        Food(1, "Лютеница", "Лютеница", "Deroni", 150),
        Food(2, "Lyutenitsa, roasted pepper and tomato relish", "Лютеница", null, 164),
        Food(3, "Лютеница", "Лютеница", "Брей!", 131),
        Food(4, "Лютеница", "лютеница", "Freshona", 145),
        Food(5, "Едросмляна лютеница", "Едросмляна лютеница", "Хоро", 140),
    ];

    [Fact]
    public void Same_named_products_go_to_the_decider_as_their_generic_food()
    {
        // Parse run 22: six "Лютеница" rows split the decider's confidence and it picked one at 0.14.
        FoodMatcher.Shortlist(Lyutenitsas, "лютеница lyutenitsa").Select(f => f.Id).Should().Equal(2, 5);
    }

    [Fact]
    public void Same_named_products_without_a_generic_go_as_the_one_with_the_middle_energy()
    {
        FoodMatcher.Shortlist(Lyutenitsas.Where(f => f.Id != 2), "лютеница").Select(f => f.Id).Should().Equal(4, 5);
    }

    [Theory]
    [InlineData("лютеница брей")]
    [InlineData("лютеница Deroni")]
    public void A_brand_the_user_named_keeps_its_group_apart(string typed)
    {
        FoodMatcher.Shortlist(Lyutenitsas, typed).Select(f => f.Id).Should().BeEquivalentTo([1, 2, 3, 4, 5]);
    }

    [Fact]
    public void Foods_with_their_own_english_names_and_the_users_own_foods_stay_apart()
    {
        FoodMatch[] foods =
        [
            Food(1, "Cheese, cottage, lowfat, 2% milkfat", "Извара", null, 84),
            Food(2, "Cheese, cottage, creamed", "Извара", null, 98),
            Food(3, "Извара", "Извара", "Мандра", 154),
            Food(4, "Извара", "Извара", null, 120, own: true),
        ];

        FoodMatcher.Shortlist(foods, "извара").Select(f => f.Id).Should().BeEquivalentTo([1, 2, 3, 4]);
    }

    [Fact]
    public async Task The_seed_offers_one_plain_lyutenitsa_and_keeps_the_lidl_bakery_foods()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var trace = new List<MatchTrace>();

        await s.Matcher.ResolveAsync("лютеница\nкроасан с масло от лидл",
        [
            new ParsedFoodItem("lyutenitsa", "лютеница", 30, FoodState.NotApplicable, null, null, new Per100g(150, 2, 15, 8)),
            new ParsedFoodItem("butter croissant", "кроасан с масло от лидл", 57, FoodState.NotApplicable, null, null, new Per100g(410, 7, 45, 22)),
        ], default, trace);

        var questions = s.MatchDecider.Calls.Single();
        questions[0].Candidates.Count(c => c.NameBg == "Лютеница").Should().Be(1);
        trace[0].Top.Select(t => t.Name).Should().OnlyHaveUniqueItems();
        questions[1].Candidates.Should().Contain(c => c.NameBg == "Кроасан с масло, Пекарна Лидл");
        questions[1].Candidates.Should().Contain(c => c.NameBg == "Мини кроасан с масло, Пекарна Лидл");
    }

    [Fact]
    public async Task A_food_named_only_in_what_a_product_is_for_is_not_that_product()
    {
        // Feedback #4: "голям дюнер" became the BIM "Пилешко месо за дюнер" as Database after the model's unsure "none".
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Answer = q => StubMatchDecider.First(q, null, 0.86m);

        var item = (await s.Matcher.ResolveAsync("голям дюнер",
            [new ParsedFoodItem("doner kebab sandwich", "дюнер", 450, FoodState.Cooked, null, null, new Per100g(220, 10, 25, 9))], default)).Single();

        item.MatchedName.Should().NotContain("за дюнер", "meat for a doner is an ingredient, not the doner");
    }

    [Theory]
    [InlineData("Пилешко месо за дюнер", "дюнер", false)]
    [InlineData("Пилешко месо за дюнер", "пилешко месо", true)]
    [InlineData("Sauce for pasta", "pasta", false)]
    [InlineData("Chicken, breast", "chicken breast", true)]
    public void Words_after_for_are_not_the_main_food(string name, string query, bool matches)
    {
        var food = new FoodMatch(1, name, name, null, 100, 1, 1, 1, null, null, null, false, false, 1);

        FoodMatcher.HeadMatches(food, query, bulgarian: true).Should().Be(matches);
    }

    [Fact]
    public async Task Items_without_candidates_are_not_sent()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        await s.Matcher.ResolveAsync("xqzj vwkq", [Parsed("xqzj vwkq", 50, FoodState.NotApplicable)], default);
        s.MatchDecider.Calls.Should().BeEmpty();

        await s.Matcher.ResolveAsync("xqzj vwkq and a banana", [Parsed("xqzj vwkq", 50, FoodState.NotApplicable), Parsed("banana", 120, FoodState.NotApplicable)], default);
        s.MatchDecider.Calls.Should().ContainSingle().Which.Count(q => q.Candidates.Count > 0).Should().Be(1);
    }

    [Fact]
    public async Task The_confirm_page_shows_the_deciders_pick()
    {
        var stub = new StubMatchDecider();
        string? picked = null;
        stub.Answer = q =>
        {
            var last = q[0].Candidates[^1];
            picked = last.Name;
            return StubMatchDecider.First(q, last.Id, 0.97m);
        };
        using var app = new AppFactory(fixture, services: s => s.AddScoped<IFoodMatchDecider>(_ => stub));
        var (client, _) = await app.SignedInClientAsync();
        var token = await AppFactory.TokenAsync(client, "/food/add");

        var response = await AppFactory.PostAsync(client, "/food/parse", token, new() { ["date"] = "2026-10-04", ["meal"] = "Lunch", ["text"] = "200g chicken breast" });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var page = await response.Content.ReadAsStringAsync();
        page.Should().Contain(WebUtility.HtmlEncode(picked!));
        page.Should().Contain($"name=\"items[0].MatchModel\" value=\"{StubMatchDecider.Model}\"");
    }

    [Fact]
    public async Task Confirmed_rows_keep_the_match_model()
    {
        using var app = new AppFactory(fixture);
        var (client, email) = await app.SignedInClientAsync();
        var token = await AppFactory.TokenAsync(client, "/food/add");
        var tag = Guid.NewGuid().ToString("N")[..8];
        var fields = new Dictionary<string, string> { ["date"] = "2026-10-04", ["meal"] = "Lunch", ["aiModel"] = "openai/gpt-6-luna" };
        void Row(int n, string name, string? foodItemId, string? matchModel)
        {
            fields[$"items[{n}].Include"] = "true";
            fields[$"items[{n}].Description"] = $"{name} {tag}";
            fields[$"items[{n}].Grams"] = "100";
            fields[$"items[{n}].Kcal"] = "100";
            fields[$"items[{n}].Protein"] = "5";
            fields[$"items[{n}].Carbs"] = "10";
            fields[$"items[{n}].Fat"] = "3";
            fields[$"items[{n}].FoodItemId"] = foodItemId ?? "";
            if (matchModel is not null)
            {
                fields[$"items[{n}].MatchModel"] = matchModel;
            }
        }

        await using var db = fixture.CreateContext(null);
        var anyFood = await db.FoodItems.Where(f => f.OwnerUserId == null).Select(f => f.Id).FirstAsync();
        Row(0, "matched", anyFood.ToString(), StubMatchDecider.Model);
        Row(1, "estimate", null, StubMatchDecider.Model);
        Row(2, "ranked", anyFood.ToString(), null);
        Row(3, "long", null, new string('x', 150));

        AppFactory.IsRedirectTo(await AppFactory.PostAsync(client, "/food/confirm", token, fields), "/food?date=2026-10-04").Should().BeTrue();

        var saved = await db.FoodLog.IgnoreQueryFilters().Where(e => e.Description.EndsWith(tag)).ToDictionaryAsync(e => e.Description.Split(' ')[0], e => e.MatchModel);
        saved.Should().BeEquivalentTo(new Dictionary<string, string?>
        {
            ["matched"] = StubMatchDecider.Model,
            ["estimate"] = StubMatchDecider.Model,
            ["ranked"] = null,
            ["long"] = new string('x', 100),
        });
    }

    [Fact]
    public async Task A_Bulgarian_plural_finds_its_singular_food_over_one_that_only_mentions_it()
    {
        // QA 2026-11-24: "кюфтета 4 броя" became USDA's elk patties, whose Bulgarian name "Еленско месо, кайма, кюфтета,
        // печени" holds the plural word, while the "Кюфте" reference food never made the top five.
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Enabled = false;
        // The reference dishes aren't published with the code (README "Food data"), so the test adds its own, as on wizard.
        var kyufte = new Plate.Core.Domain.FoodItem
        {
            Name = "Bulgarian grilled minced-meat patty (kyufte)", NameBg = "Кюфте", Source = Plate.Core.Domain.FoodSource.Reference,
            KcalPer100g = 284, ProteinPer100g = 30.2m, CarbsPer100g = 11.5m, FatPer100g = 13,
        };
        s.Db.FoodItems.Add(kyufte);
        await s.Db.SaveChangesAsync();
        var item = new ParsedFoodItem("meatballs, beef and pork, cooked", "кюфтета", 300, FoodState.Cooked, null, null, new Per100g(250, 15, 5, 20));
        var trace = new List<MatchTrace>();

        var row = (await s.Matcher.ResolveAsync("кюфтета 4 броя", [item], default, trace)).Single();

        row.FoodItemId.Should().Be(kyufte.Id);
        trace.Single().Top.Should().NotContain(t => t.Name.StartsWith("Elk"));
    }

    [Fact]
    public async Task Bulgarian_typed_in_Latin_letters_finds_its_Cyrillic_product()
    {
        // QA 2026-11-24 M4: "boza 1 чаша" found no candidates at all, though nine "Боза" products have Cyrillic names
        // only, so it became an estimate after the longest wait.
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Enabled = false;
        var item = new ParsedFoodItem("boza", "boza", 250, FoodState.NotApplicable, null, null, new Per100g(60, 0.5m, 14, 0.1m));

        var row = (await s.Matcher.ResolveAsync("boza 1 чаша", [item], default)).Single();

        row.FoodItemId.Should().NotBeNull();
        (await s.Db.FoodItems.SingleAsync(f => f.Id == row.FoodItemId)).NameBg.Should().StartWithEquivalentOf("боза");
        row.Typed.Should().Be("boza", "the row keeps what the user wrote");
    }

    [Fact]
    public async Task The_decider_is_offered_the_Cyrillic_products_for_Latin_Bulgarian()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var item = new ParsedFoodItem("boza", "boza", 250, FoodState.NotApplicable, null, null, new Per100g(60, 0.5m, 14, 0.1m));

        await s.Matcher.ResolveAsync("boza 1 чаша", [item], default);

        s.MatchDecider.Calls.Should().ContainSingle().Which.Single().Candidates
            .Should().Contain(c => c.NameBg != null && c.NameBg.StartsWith("Боза", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_brand_written_without_its_space_steers_the_match_to_its_products()
    {
        // QA 2026-11-24 M3: "кроасан 7days" became USDA's apple croissant (254 kcal) over eleven 7 Days croissants.
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Enabled = false;
        var item = new ParsedFoodItem("croissant", "кроасан 7days", 60, FoodState.NotApplicable, null, null, new Per100g(400, 8, 45, 21));

        var row = (await s.Matcher.ResolveAsync("кроасан 7days, капучино", [item], default)).Single();

        var food = await s.Db.FoodItems.SingleAsync(f => f.Id == row.FoodItemId);
        food.Brand.Should().BeEquivalentTo("7 Days");
    }

    [Theory]
    [InlineData("кюфтета", "кюфте", true)]
    [InlineData("кебапчета", "кебапче", true)]
    [InlineData("котлета", "котлет", true)]
    [InlineData("ябълки", "ябълка", true)]
    [InlineData("суши", "круши", false)]
    [InlineData("кафе", "кафета", true)]
    public void Bulgarian_word_forms_meet_across_number(string typed, string named, bool meet) =>
        FoodMatcher.Forms(named).Contains(FoodMatcher.Stem(typed)).Should().Be(meet);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Coffee_with_milk_is_offered_as_itself(bool decider)
    {
        // QA 2026-11-24: "кафе с мляко" became a sweetened bottled coffee drink (71 kcal per 100 g, 2 of 3 runs) or soy
        // coffee; nothing in the database was plain coffee with milk.
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Enabled = decider;
        var coffee = await s.Db.FoodItems.SingleAsync(f => f.Source == Plate.Core.Domain.FoodSource.Reference && f.NameBg == "Кафе с мляко");
        var item = new ParsedFoodItem("coffee with milk", "кафе с мляко", 150, FoodState.NotApplicable, null, null, new Per100g(40, 1.5m, 4, 1.5m));

        var row = (await s.Matcher.ResolveAsync("кафе с мляко", [item], default)).Single();

        if (decider)
        {
            s.MatchDecider.Calls.Single()[0].Candidates[0].Id.Should().Be(coffee.Id, "the decider leans to the first option");
        }
        else
        {
            row.FoodItemId.Should().Be(coffee.Id);
            row.Notes.Should().Contain(n => n.Format.StartsWith("These values are estimated"));
        }
    }

    [Fact]
    public async Task Plain_fruit_salad_does_not_match_canned_fruit_salad()
    {
        // Feedback #6 (run 15): "600g fruit salad" matched "Плодова салата, консерва във вода" at High confidence even
        // after the decider picked none at 0.62.
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Enabled = false;
        var item = new ParsedFoodItem("fruit salad", "fruit salad", 600, FoodState.NotApplicable, null, null, new Per100g(50, 0.5m, 12.5m, 0.2m, 1.8m, 0.03m));

        var row = (await s.Matcher.ResolveAsync("600g fruit salad", [item], default)).Single();

        row.FoodItemId.Should().BeNull("fresh fruit salad is not in the catalogue and canned fruit salad in water/syrup is not a match");
        row.Confidence.Should().Be(Confidence.Low);
        row.Per100.Kcal.Should().Be(50);

        // Even with the decider returning an unsure "none" at 0.62, Rank does not override it with canned fruit salad.
        s.MatchDecider.Enabled = true;
        s.MatchDecider.Answer = q => StubMatchDecider.First(q, null, 0.62m);
        var withDecider = (await s.Matcher.ResolveAsync("600g fruit salad", [item], default)).Single();
        withDecider.FoodItemId.Should().BeNull();
        withDecider.Confidence.Should().Be(Confidence.Low);

        // Explicitly asking for canned fruit salad still finds it.
        s.MatchDecider.Enabled = false;
        var cannedItem = new ParsedFoodItem("canned fruit salad", "плодова салата консерва", 200, FoodState.NotApplicable, null, null, new Per100g(50, 0.5m, 12.5m, 0.2m));
        var cannedRow = (await s.Matcher.ResolveAsync("200g canned fruit salad", [cannedItem], default)).Single();
        cannedRow.FoodItemId.Should().NotBeNull();
    }

    [Theory]
    [InlineData("grated kashkaval", "kashkaval")]
    [InlineData("grated kashkaval cheese", "kashkaval cheese")]
    [InlineData("kashkaval, finely grated", "kashkaval")]
    [InlineData("chopped onion", "onion")]
    [InlineData("thinly-sliced cucumber", "cucumber")]
    [InlineData("shredded mozzarella", "mozzarella")]
    [InlineData("настърган кашкавал", "кашкавал")]
    [InlineData("настъргана моцарела", "моцарела")]
    [InlineData("ситно нарязан лук", "лук")]
    [InlineData("прясно настърган кашкавал", "кашкавал")]
    [InlineData("нарязано прясно зеле", "прясно зеле")]
    [InlineData("прясно мляко", "прясно мляко")]
    [InlineData("seeded roll", "seeded roll")]
    [InlineData("shaved ice", "shaved ice")]
    [InlineData("crushed tomatoes", "crushed tomatoes")]
    [InlineData("trimmed beef", "trimmed beef")]
    [InlineData("peeled potatoes", "peeled potatoes")]
    [InlineData("белени картофи", "белени картофи")]
    [InlineData("накъсано свинско", "накъсано свинско")]
    [InlineData("кълцана наденица", "кълцана наденица")]
    [InlineData("fried kashkaval", "fried kashkaval")]
    [InlineData("smoked kashkaval", "smoked kashkaval")]
    [InlineData("dried tomatoes", "dried tomatoes")]
    [InlineData("breaded kashkaval", "breaded kashkaval")]
    [InlineData("canned tomatoes", "canned tomatoes")]
    [InlineData("minced beef", "minced beef")]
    [InlineData("ground beef", "ground beef")]
    [InlineData("mashed potatoes", "mashed potatoes")]
    [InlineData("паниран кашкавал", "паниран кашкавал")]
    [InlineData("пушен кашкавал", "пушен кашкавал")]
    [InlineData("сушени домати", "сушени домати")]
    [InlineData("grated", "grated")]
    public void Mechanical_preparation_words_are_stripped_without_dropping_food_changing_words(string input, string expected) =>
        FoodMatcher.StripPreparation(input).Should().Be(expected);

    [Theory]
    [InlineData("Sliced bread", "Sliced bread", "Sliced bread")]
    [InlineData("Нарязан хляб", "Нарязан хляб", "Нарязан хляб")]
    [InlineData("Настърган кашкавал", "Настърган кашкавал", "Настърган кашкавал")]
    [InlineData("Shredded chicken", "Shredded chicken", "Shredded chicken")]
    public async Task Users_own_food_named_with_a_cut_word_beats_shared_generic_foods(string nameEn, string nameOriginal, string ownName)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var own = await s.Foods.CreateManualAsync(ownName, null, new Per100g(250, 12, 30, 8), null, share: false, default);
        var item = new ParsedFoodItem(nameEn, nameOriginal, 100, FoodState.NotApplicable, null, null, new Per100g(250, 12, 30, 8));

        s.MatchDecider.Enabled = false;
        (await s.Matcher.ResolveAsync(nameOriginal, [item], default)).Single().FoodItemId.Should().Be(own.Id);

        s.MatchDecider.Enabled = true;
        s.MatchDecider.Answer = q => StubMatchDecider.First(q, null, 0.56m);
        (await s.Matcher.ResolveAsync(nameOriginal, [item], default)).Single().FoodItemId.Should().Be(own.Id);
        s.MatchDecider.Calls.Should().BeEmpty("a supported own food stands without asking the decider");
    }

    [Theory]
    [InlineData("shredded wheat", "shredded wheat", "shredded wheat", "durum")]
    [InlineData("crushed tomatoes", "crushed tomatoes", "crushed", "green")]
    [InlineData("pulled pork", "накъсано свинско", "pulled pork", "tenderloin")]
    [InlineData("trimmed beef", "trimmed beef", "trimmed", "ground")]
    [InlineData("chopped ham", "chopped ham", "chopped", "minced")]
    [InlineData("grated parmesan", "grated parmesan", "grated", "hard")]
    public async Task Foods_named_by_their_cut_keep_their_as_written_match(string nameEn, string nameOriginal, string mustContain, string mustNotContain)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var item = new ParsedFoodItem(nameEn, nameOriginal, 100, FoodState.NotApplicable, null, null, new Per100g(200, 10, 20, 5));

        foreach (var withDecider in new[] { false, true })
        {
            s.MatchDecider.Enabled = withDecider;
            s.MatchDecider.Answer = q => StubMatchDecider.First(q, null, 0.56m);
            var row = (await s.Matcher.ResolveAsync(nameOriginal, [item], default)).Single();
            row.FoodItemId.Should().NotBeNull();
            var food = await s.Db.FoodItems.SingleAsync(f => f.Id == row.FoodItemId);
            (food.Name + " " + food.NameBg).ToLowerInvariant().Should().Contain(mustContain).And.NotContain(mustNotContain);
        }
    }

    [Fact]
    public async Task Sliced_red_pepper_is_the_vegetable_not_cayenne()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Enabled = false;
        var item = new ParsedFoodItem("sliced red pepper", "sliced red pepper", 150, FoodState.Raw, null, null, new Per100g(200, 15, 10, 8));

        (await s.Matcher.ResolveAsync("sliced red pepper", [item], default)).Single().MatchedName.Should().Be("Peppers, sweet, red, raw");
    }

    [Theory]
    [InlineData("sliced sausage", "рязана наденица", "pork sausage")] // as written: only a liver sausage sold sliced
    [InlineData("chopped sausage", "кълцана наденица", "sausage")] // the retry on "sausage": any plain sausage, as for "наденица"
    public async Task Cut_sausage_matches_a_sausage(string nameEn, string nameOriginal, string mustContain)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Enabled = false;
        var item = Parsed(nameEn, 150, FoodState.NotApplicable) with { NameOriginal = nameOriginal };

        var row = (await s.Matcher.ResolveAsync(nameOriginal, [item], default)).Single();

        row.FoodItemId.Should().NotBeNull();
        (row.MatchedNameEn ?? row.MatchedName).Should().MatchRegex("(?i)sausage|наденица").And.ContainEquivalentOf(mustContain);
    }

    [Theory]
    [InlineData("shredded wheat")]
    [InlineData("chopped ham")]
    [InlineData("grated parmesan")]
    public async Task Shortlist_keeps_its_order_when_the_name_as_written_has_a_supported_match(string query)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var item = new ParsedFoodItem(query, query, 100, FoodState.NotApplicable, null, null, new Per100g(200, 10, 20, 5));

        await s.Matcher.ResolveAsync(query, [item], default);

        var closest = FoodMatcher.Shortlist(await s.Foods.SearchAsync(query, 50, 0.3, default), $"{query} {query}");
        ShouldKeepTheClosestNames(s.MatchDecider.Calls.Single()[0].Candidates, closest);
    }

    /// <summary>The options are the closest names in order, but for the last places, which the ranking's best foods may take.</summary>
    private static void ShouldKeepTheClosestNames(IReadOnlyList<MatchCandidate> options, IReadOnlyList<FoodMatch> closest)
    {
        options.Should().HaveCountLessThanOrEqualTo(50);
        options.Take(38).Select(c => c.Id).Should().Equal(closest.Take(38).Select(c => c.Id));
    }

    [Theory]
    [InlineData("seeded roll", "seeded roll", FoodState.NotApplicable)]
    [InlineData("seeded bread", "seeded bread", FoodState.NotApplicable)]
    [InlineData("shaved ice", "shaved ice", FoodState.NotApplicable)]
    [InlineData("crushed ice", "crushed ice", FoodState.NotApplicable)]
    [InlineData("peeled potatoes", "peeled potatoes", FoodState.Raw)]
    [InlineData("sliced seitan", "нарязан сейтан", FoodState.NotApplicable)]
    [InlineData("sliced chicken breast", "sliced chicken breast", FoodState.Cooked)]
    [InlineData("diced vegetables", "diced vegetables", FoodState.Raw)] // soy oil "for popcorn and flavoring vegetables"
    [InlineData("diced vegetables", "нарязани зеленчуци", FoodState.Raw)]
    [InlineData("sliced smoked cheese", "sliced smoked cheese", FoodState.NotApplicable)] // smoked sausage with cheese
    [InlineData("sliced bread and butter", "sliced bread and butter", FoodState.NotApplicable)] // cucumber pickles
    [InlineData("grated halloumi", "grated halloumi", FoodState.NotApplicable)]
    [InlineData("grated halloumi", "настърган халуми", FoodState.NotApplicable)]
    [InlineData("breaded halloumi", "паниран халуми", FoodState.NotApplicable)]
    [InlineData("smoked kashkaval", "smoked kashkaval", FoodState.NotApplicable)]
    public async Task Absent_or_ambiguous_cut_foods_stay_estimates_instead_of_landing_on_wrong_products(string nameEn, string nameOriginal, FoodState state)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        await AddKashkavalAsync(s);
        var item = new ParsedFoodItem(nameEn, nameOriginal, 150, state, null, null, new Per100g(200, 15, 10, 8));

        foreach (var withDecider in new[] { false, true })
        {
            s.MatchDecider.Enabled = withDecider;
            s.MatchDecider.Answer = q => StubMatchDecider.First(q, null, 0.56m);
            var row = (await s.Matcher.ResolveAsync(nameOriginal, [item], default)).Single();
            row.FoodItemId.Should().BeNull();
            row.Confidence.Should().Be(Confidence.Low);
        }
    }

    [Fact]
    public async Task Chopped_fresh_cabbage_keeps_fresh_and_puts_fresh_cabbage_ahead_of_sauerkraut()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var item = new ParsedFoodItem("chopped fresh cabbage", "нарязано прясно зеле", 200, FoodState.Raw, null, null, new Per100g(25, 1.3m, 5.8m, 0.1m));

        s.MatchDecider.Enabled = false;
        var ranked = (await s.Matcher.ResolveAsync("200 г нарязано прясно зеле", [item], default)).Single();
        ranked.FoodItemId.Should().NotBeNull();
        var food = await s.Db.FoodItems.SingleAsync(f => f.Id == ranked.FoodItemId);
        (food.NameBg ?? food.Name).ToLowerInvariant().Should().Contain("прясно").And.NotContain("кисел");

        s.MatchDecider.Enabled = true;
        s.MatchDecider.Answer = q => StubMatchDecider.First(q, null, 0.56m);
        var withDecider = (await s.Matcher.ResolveAsync("200 г нарязано прясно зеле", [item], default)).Single();
        withDecider.FoodItemId.Should().Be(ranked.FoodItemId);
        var candidates = s.MatchDecider.Calls.Single()[0].Candidates;
        var firstFresh = candidates.ToList().FindIndex(c => (c.NameBg ?? c.Name).Contains("Зеле, прясно", StringComparison.OrdinalIgnoreCase));
        var firstSauerkraut = candidates.ToList().FindIndex(c => (c.NameBg ?? c.Name).Contains("Кисело зеле", StringComparison.OrdinalIgnoreCase));
        firstFresh.Should().BeGreaterThanOrEqualTo(0);
        if (firstSauerkraut >= 0) firstFresh.Should().BeLessThan(firstSauerkraut);
    }

    [Theory]
    [InlineData("kashkaval", "kashkaval")]
    [InlineData("grated kashkaval", "grated kashkaval")]
    [InlineData("grated kashkaval cheese", "grated kashkaval cheese")]
    [InlineData("kashkaval", "кашкавал")]
    [InlineData("grated kashkaval", "настърган кашкавал")]
    [InlineData("настърган кашкавал", "настърган кашкавал")]
    public async Task Grated_kashkaval_matches_in_English_and_Bulgarian_and_keeps_kashkaval_first_in_shortlist(string nameEn, string nameOriginal)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        await AddKashkavalAsync(s);
        s.Db.FoodItems.Add(new Plate.Core.Domain.FoodItem
        {
            Name = "Cheese, kashkaval, sheep's milk", NameBg = "Кашкавал овчи", Source = Plate.Core.Domain.FoodSource.Reference,
            KcalPer100g = 384, ProteinPer100g = 25, CarbsPer100g = 1.2m, FatPer100g = 31,
        });
        await s.Db.SaveChangesAsync();

        var item = new ParsedFoodItem(nameEn, nameOriginal, 400, FoodState.NotApplicable, null, null, new Per100g(354, 24, 1, 28));
        var inspection = new List<RankingInspection>();

        s.MatchDecider.Enabled = false;
        var rankedRow = (await s.Matcher.ResolveAsync($"400 g {nameOriginal}", [item], default, inspectRanking: inspection)).Single();
        rankedRow.FoodItemId.Should().NotBeNull();
        inspection.Single().Reason.Should().Be("everyday default");
        var matched = await s.Db.FoodItems.SingleAsync(f => f.Id == rankedRow.FoodItemId);
        (matched.Name + " " + matched.NameBg).ToLowerInvariant().Should().ContainAny("kashkaval", "кашкавал");

        s.MatchDecider.Enabled = true;
        s.MatchDecider.Answer = q => StubMatchDecider.First(q, null, 0.56m);
        var deciderRow = (await s.Matcher.ResolveAsync($"400 g {nameOriginal}", [item], default)).Single();
        deciderRow.FoodItemId.Should().NotBeNull();
        var candidates = s.MatchDecider.Calls.Single()[0].Candidates;
        candidates.First().Name.ToLowerInvariant().Should().ContainAny("kashkaval", "кашкавал");
        if (nameEn.Equals("grated kashkaval", StringComparison.OrdinalIgnoreCase) && nameOriginal.Equals("grated kashkaval", StringComparison.OrdinalIgnoreCase))
        {
            // Stripped fallback succeeded, so BulgarianLatin did not flood the shortlist with Bulgarian products.
            candidates.Should().NotContain(c => c.NameBg == "Кашкавал");
        }
    }

    [Theory]
    [InlineData("diced onion", "diced onion", "onion")]
    [InlineData("finely chopped onion", "ситно нарязан лук", "лук")]
    [InlineData("sliced cucumber", "sliced cucumber", "cucumber")]
    [InlineData("shredded cheddar", "shredded cheddar", "cheddar")]
    [InlineData("finely chopped tomatoes", "ситно нарязани домати", "домат")]
    public async Task Mechanical_preparation_words_match_plain_foods_generally(string nameEn, string nameOriginal, string expectedWord)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var item = new ParsedFoodItem(nameEn, nameOriginal, 100, FoodState.Raw, null, null, new Per100g(50, 2, 8, 1));

        foreach (var withDecider in new[] { false, true })
        {
            s.MatchDecider.Enabled = withDecider;
            s.MatchDecider.Answer = q => StubMatchDecider.First(q, null, 0.56m);
            var row = (await s.Matcher.ResolveAsync(nameOriginal, [item], default)).Single();
            row.FoodItemId.Should().NotBeNull();
            var food = await s.Db.FoodItems.SingleAsync(f => f.Id == row.FoodItemId);
            (food.Name + " " + food.NameBg).ToLowerInvariant().Should().Contain(expectedWord);
            (food.Name + " " + food.NameBg).ToLowerInvariant().Should().NotContain("frozen").And.NotContain("canned").And.NotContain("замраз").And.NotContain("консерв");
        }
    }

    [Fact]
    public async Task Chopped_onion_keeps_its_as_written_match_and_shortlist()
    {
        // "Onions, frozen, chopped, unprepared" already satisfies the as-written identity check for "chopped onion".
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var item = new ParsedFoodItem("chopped onion", "chopped onion", 150, FoodState.Raw, null, null, new Per100g(40, 1, 9, 0.1m));

        s.MatchDecider.Enabled = false;
        var ranked = (await s.Matcher.ResolveAsync("150 g chopped onion", [item], default)).Single();
        ranked.FoodItemId.Should().NotBeNull();
        (ranked.MatchedNameEn ?? ranked.MatchedName).Should().ContainEquivalentOf("onion");

        s.MatchDecider.Enabled = true;
        s.MatchDecider.Answer = q => StubMatchDecider.First(q, null, 0.56m);
        var withDecider = (await s.Matcher.ResolveAsync("150 g chopped onion", [item], default)).Single();
        withDecider.FoodItemId.Should().Be(ranked.FoodItemId);
        var closest = FoodMatcher.Shortlist(await s.Foods.SearchAsync("chopped onion", 50, 0.3, default), "chopped onion chopped onion");
        ShouldKeepTheClosestNames(s.MatchDecider.Calls.Single()[0].Candidates, closest);
    }

    [Fact]
    public async Task Smoked_kashkaval_matches_smoked_kashkaval_not_plain()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Enabled = false;
        var item = new ParsedFoodItem("smoked kashkaval", "пушен кашкавал", 100, FoodState.NotApplicable, null, null, new Per100g(340, 24, 1, 27));

        var row = (await s.Matcher.ResolveAsync("100 г пушен кашкавал", [item], default)).Single();

        row.FoodItemId.Should().NotBeNull();
        var food = await s.Db.FoodItems.SingleAsync(f => f.Id == row.FoodItemId);
        (food.NameBg ?? food.Name).ToLowerInvariant().Should().Contain("пушен");
    }

    // The seed has no reference kashkaval, which production has.
    private static async Task AddKashkavalAsync(UserScope s)
    {
        s.Db.FoodItems.Add(new Plate.Core.Domain.FoodItem
        {
            Name = "Cheese, kashkaval, cow's milk", NameBg = "Кашкавал краве", Source = Plate.Core.Domain.FoodSource.Reference,
            KcalPer100g = 358, ProteinPer100g = 24, CarbsPer100g = 1.4m, FatPer100g = 28,
        });
        await s.Db.SaveChangesAsync();
    }

    [Theory]
    [InlineData("oil", "нарязано олио")]
    [InlineData("vegetable oil", "нарязано олио")]
    [InlineData("diced vegetable oil", "diced vegetable oil")]
    public async Task An_oil_left_unspecified_once_the_cut_word_is_dropped_defaults_to_sunflower_everywhere(string nameEn, string nameOriginal)
    {
        // The ranking and Identity read the stripped names, so the shortlist and the question have to as well: read as
        // written, "нарязано олио" is a specific name and its shortlist was sliced ham and chicken.
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var item = Parsed(nameEn, 30, FoodState.NotApplicable) with { NameOriginal = nameOriginal };

        s.MatchDecider.Enabled = false;
        var ranked = (await s.Matcher.ResolveAsync(nameOriginal, [item], default)).Single();
        s.MatchDecider.Enabled = true;
        s.MatchDecider.Answer = q => StubMatchDecider.First(q, null, 0.56m);
        var withDecider = (await s.Matcher.ResolveAsync(nameOriginal, [item], default)).Single();

        (ranked.MatchedNameEn ?? ranked.MatchedName).Should().ContainEquivalentOf("Oil, sunflower");
        ranked.Confidence.Should().Be(Confidence.High);
        ranked.Typed.Should().Be(nameOriginal, "the row keeps the words as written");
        withDecider.FoodItemId.Should().Be(ranked.FoodItemId);
        var question = s.MatchDecider.Calls.Single().Single();
        question.Item.NameEn.Should().Be("sunflower oil");
        question.Item.NameOriginal.Should().Be(nameOriginal);
        question.Candidates.First().Name.Should().MatchRegex("(?i)sunflower|слънчоглед");
        question.Candidates.Should().NotContain(c => c.Name.Contains("нарязано", StringComparison.OrdinalIgnoreCase)
            || c.Name.Contains("palm kernel", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("grated coconut oil", "настъргано кокосово олио", "Oil, coconut")]
    [InlineData("oil", "настъргано кокосово масло", "Oil, coconut")]
    [InlineData("grated coconut oil", "олио", "Oil, coconut")]
    [InlineData("olive oil", "нарязано олио", "Oil, olive")]
    [InlineData("oil", "grated kashkaval", "Cheese, kashkaval")]
    [InlineData("oil", "настърган кашкавал", "Cheese, kashkaval")]
    public async Task A_cut_specific_food_beside_a_generic_oil_name_is_looked_up_without_the_cut_word(string nameEn, string nameOriginal, string expected)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        await AddKashkavalAsync(s);
        var item = Parsed(nameEn, 30, FoodState.NotApplicable) with { NameOriginal = nameOriginal };

        foreach (var withDecider in new[] { false, true })
        {
            s.MatchDecider.Enabled = withDecider;
            s.MatchDecider.Answer = q => StubMatchDecider.First(q, null, 0.56m);
            var row = (await s.Matcher.ResolveAsync(nameOriginal, [item], default)).Single();
            row.FoodItemId.Should().NotBeNull();
            (row.MatchedNameEn ?? row.MatchedName).Should().ContainEquivalentOf(expected);
        }

        var question = s.MatchDecider.Calls.Single().Single();
        question.Item.NameEn.Should().Be(expected.Contains("kashkaval") ? "Cheese, kashkaval, cow's milk" : nameEn, "a specific name is not rewritten to sunflower oil");
        question.Candidates.First().Name.Should().ContainEquivalentOf(expected);
    }

    [Theory]
    [InlineData("sliced olives in oil", "маслини в олио")]
    [InlineData("sliced olives in oil", "sliced olives in oil")]
    [InlineData("sliced olives with oil", "sliced olives with oil")]
    [InlineData("sliced olives with oil", "нарязани маслини с олио")]
    public async Task A_cut_food_kept_in_oil_does_not_become_the_oil(string nameEn, string nameOriginal)
    {
        // Without the cut word "olives in oil" has every identifying word of "Oil, olive, salad or cooking" (884 kcal).
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Enabled = false;

        var row = (await s.Matcher.ResolveAsync(nameOriginal, [Parsed(nameEn, 30, FoodState.NotApplicable) with { NameOriginal = nameOriginal }], default)).Single();

        (row.MatchedNameEn ?? row.MatchedName ?? "").Should().NotStartWithEquivalentOf("Oil");
        row.Per100.Kcal.Should().NotBe(884);
    }

    [Theory]
    [InlineData("sliced bread with seeds", "sliced bread with seeds")]
    [InlineData("sliced bread with seeds", "нарязан хляб със семена")]
    public async Task A_cut_food_with_something_in_its_name_still_matches_that_food(string nameEn, string nameOriginal)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Enabled = false;

        var row = (await s.Matcher.ResolveAsync(nameOriginal, [Parsed(nameEn, 60, FoodState.NotApplicable) with { NameOriginal = nameOriginal }], default)).Single();

        (row.MatchedNameEn ?? row.MatchedName).Should().MatchRegex("(?i)bread|хляб").And.MatchRegex("(?i)seed|семена");
    }

    [Theory]
    [InlineData("Нарязан кашкавал", false)]
    [InlineData("Сандвич с нарязан кашкавал", true)] // the typed words are only part of its name
    [InlineData(null, true)]
    public async Task A_users_own_food_of_exactly_the_typed_name_wins_over_the_retry(string? ownName, bool shared)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var own = ownName is null ? null : await s.Foods.CreateManualAsync(ownName, null, new Per100g(300, 20, 2, 24), null, share: false, default);
        var item = Parsed("sliced kashkaval", 50, FoodState.NotApplicable) with { NameOriginal = "нарязан кашкавал" };

        s.MatchDecider.Enabled = false;
        var row = (await s.Matcher.ResolveAsync("нарязан кашкавал", [item], default)).Single();
        s.MatchDecider.Enabled = true;
        await s.Matcher.ResolveAsync("нарязан кашкавал", [item], default);

        if (shared) row.MatchedName.Should().BeOneOf("Кашкавал", "Cheese, kashkaval, cow's milk"); // the second once another test has added it
        else
        {
            row.FoodItemId.Should().Be(own!.Id, "the shared food must not take the place of the user's own");
            s.MatchDecider.Calls.Should().BeEmpty("its name says which food it is");
        }
    }

    [Fact]
    public async Task A_cut_everyday_food_is_not_a_shops_bag_of_it()
    {
        // Matchbench c202: a maker's frozen diced onion has every word of "diced onion".
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Enabled = false;
        s.Db.FoodItems.Add(new FoodItem
        {
            Name = "Frozen diced onion", NameBg = "Замразен лук на кубчета", Brand = "Белс", Source = FoodSource.Reference,
            KcalPer100g = 42, ProteinPer100g = 1, CarbsPer100g = 8, FatPer100g = 0,
        });
        await s.Db.SaveChangesAsync();

        async Task<string> Match(string typed) =>
            (await s.Matcher.ResolveAsync(typed, [Parsed(typed, 100, FoodState.Raw) with { NameOriginal = typed }], default)).Single() is var row
                ? row.MatchedNameEn ?? row.MatchedName! : "";

        (await Match("diced onion")).Should().StartWith("Onions").And.NotContain("frozen");
        (await Match("diced onion Белс")).Should().Be("Frozen diced onion");
    }

    [Theory]
    [InlineData("diced onion", "diced onion", "Onions, cooked, boiled, drained, without salt")]
    [InlineData("finely chopped onion", "ситно нарязан лук", "Сос кокос и лук")] // has no English name: only "лук" finds it
    [InlineData("oil", "настърган кашкавал", "Кашкавал Витоша")]
    public async Task The_shortlist_after_the_retry_adds_foods_the_words_as_written_miss(string nameEn, string nameOriginal, string added)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var item = Parsed(nameEn, 100, FoodState.NotApplicable) with { NameOriginal = nameOriginal };

        await s.Matcher.ResolveAsync(nameOriginal, [item], default);

        var asWritten = (await s.Foods.SearchAsync(nameEn, 50, 0.3, default)).Concat(await s.Foods.SearchAsync(nameOriginal, 50, 0.3, default));
        asWritten.Should().NotContain(f => f.Name == added, "precondition");
        s.MatchDecider.Calls.Single().Single().Candidates.Should().Contain(c => c.Name == added);
    }

    [Fact]
    public async Task The_shortlist_beside_a_generic_oil_name_keeps_what_the_cut_name_finds_as_written()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        await AddKashkavalAsync(s);
        var item = Parsed("oil", 30, FoodState.NotApplicable) with { NameOriginal = "grated kashkaval" };

        await s.Matcher.ResolveAsync("grated kashkaval", [item], default);

        var candidates = s.MatchDecider.Calls.Single().Single().Candidates;
        candidates.First().Name.Should().Contain("kashkaval");
        candidates.Should().Contain(c => c.Name == "Cheese, parmesan, grated");
    }

    [Theory]
    [InlineData("Нарязано олио", "нарязано олио", "нарязано олио")]
    [InlineData("Sliced oil", "oil", "sliced oil")]
    public async Task A_users_own_oil_named_with_a_cut_word_matches_as_written_before_the_retry_and_the_oil_default(string ownName, string nameEn, string nameOriginal)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var own = await s.Foods.CreateManualAsync(ownName, null, new Per100g(700, 0, 0, 80), null, share: false, default);
        var item = Parsed(nameEn, 30, FoodState.NotApplicable) with { NameOriginal = nameOriginal };

        var row = (await s.Matcher.ResolveAsync(nameOriginal, [item], default)).Single();

        row.FoodItemId.Should().Be(own.Id);
        s.MatchDecider.Calls.Should().BeEmpty("the user's own food stands without asking the decider");
    }

    [Theory]
    [InlineData("grated kashkaval", "kashkaval", "Cheese, kashkaval", false)] // the retry answers, so no Cyrillic reading
    [InlineData("grated coconut oil", "olio", "Oil, coconut", false)] // nor may a reading of "олио" default it to sunflower
    [InlineData("oil", "zehtin", "Oil, olive", true)] // no cutting word: the specific Latin name is read in Cyrillic
    [InlineData("vegetable oil", "olio", "Oil, sunflower", true)]
    public async Task The_cut_word_retry_comes_before_the_Cyrillic_reading_and_the_oil_rules_apply_to_both(string nameEn, string nameOriginal, string expected, bool read)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        await AddKashkavalAsync(s);
        s.MatchDecider.Answer = q => StubMatchDecider.First(q, null, 0.56m);
        var item = Parsed(nameEn, 30, FoodState.NotApplicable) with { NameOriginal = nameOriginal };

        var row = (await s.Matcher.ResolveAsync(nameOriginal, [item], default)).Single();

        (row.MatchedNameEn ?? row.MatchedName).Should().ContainEquivalentOf(expected);
        // Only a reading reaches foods whose one name is Cyrillic.
        s.MatchDecider.Calls.Single().Single().Candidates.Any(c => c.Name.Any(ch => ch is >= 'а' and <= 'я')).Should().Be(read);
    }

    [Fact]
    public async Task A_recipe_with_oil_and_grated_kashkaval_matches_both_and_every_other_item_as_on_its_own()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        await AddKashkavalAsync(s);
        (string En, FoodState State)[] ingredients =
        [
            ("oil", FoodState.NotApplicable), ("grated kashkaval", FoodState.NotApplicable), ("diced onion", FoodState.Raw), ("garlic", FoodState.Raw),
            ("carrots", FoodState.Raw), ("potatoes", FoodState.Raw), ("ground beef", FoodState.Raw), ("eggs", FoodState.Raw), ("whole milk", FoodState.NotApplicable),
            ("plain yogurt", FoodState.NotApplicable), ("wheat flour", FoodState.NotApplicable), ("butter", FoodState.NotApplicable), ("olive oil", FoodState.NotApplicable),
            ("crushed tomatoes", FoodState.NotApplicable), ("tomato paste", FoodState.NotApplicable), ("red bell pepper", FoodState.Raw), ("mushrooms", FoodState.Raw),
            ("white rice", FoodState.Raw), ("parsley", FoodState.Raw), ("salt", FoodState.NotApplicable), ("black pepper", FoodState.NotApplicable),
            ("paprika", FoodState.NotApplicable), ("sugar", FoodState.NotApplicable),
        ];
        var items = ingredients.Select(i => Parsed(i.En, 100, i.State)).ToList();
        items.Should().HaveCount(23);
        s.MatchDecider.Answer = q => StubMatchDecider.First(q, null, 0.56m);

        foreach (var withDecider in new[] { false, true })
        {
            s.MatchDecider.Enabled = withDecider;
            s.MatchDecider.Calls.Clear();
            var rows = await s.Matcher.ResolveAsync("moussaka", items, default);

            rows.Should().HaveCount(23);
            rows.Select(r => r.Typed).Should().Equal(items.Select(i => i.NameOriginal));
            rows[0].MatchedName.Should().Contain("Oil, sunflower");
            rows[1].MatchedName.Should().Contain("kashkaval");
            rows[12].MatchedName.Should().Contain("Oil, olive");
            if (withDecider)
            {
                var questions = s.MatchDecider.Calls.Single();
                questions[0].Item.NameEn.Should().Be("sunflower oil");
                questions[13].Item.NameEn.Should().Be("crushed tomatoes", "it is not an everyday word");
                questions[22].Item.NameEn.Should().Be("Sugars, granulated");
                questions[1].Candidates.First().Name.Should().Contain("kashkaval");
            }

            for (var n = 0; n < items.Count; n++)
            {
                (await s.Matcher.ResolveAsync(items[n].NameOriginal, [items[n]], default)).Single().FoodItemId
                    .Should().Be(rows[n].FoodItemId, $"{items[n].NameEn} matches the same alone and in the recipe");
            }
        }
    }

    [Fact]
    public void Ranking_reads_raw_state_from_the_english_name_and_does_not_award_exact_match_on_state_mismatch()
    {
        var rawReference = new FoodMatch(1, "Beef, ground, raw", "Телешка кайма", null, 332, 14, 0, 30, 0, null, null, false, false, 1.0);
        var rawProduct = new FoodMatch(2, "Телешка кайма", "Телешка кайма", "Деком", 248, 14.8m, 2.4m, 19.8m, 0, 12.7m, null, false, false, 1.0);
        var cookedBeef = new FoodMatch(3, "Beef, ground, unspecified fat content, cooked", "Телешка кайма, сготвена", null, 240, 25.07m, 0.62m, 14.53m, 0, null, null, false, false, 1.0);

        FoodMatcher.Rank(cookedBeef, "телешка кайма", FoodState.Cooked, bulgarian: true)
            .Should().BeGreaterThan(FoodMatcher.Rank(rawReference, "телешка кайма", FoodState.Cooked, bulgarian: true));
        FoodMatcher.Rank(cookedBeef, "телешка кайма", FoodState.Cooked, bulgarian: true)
            .Should().BeGreaterThan(FoodMatcher.Rank(rawProduct, "телешка кайма", FoodState.Cooked, bulgarian: true));

        var rawCarrots = new FoodMatch(4, "Carrots, raw", "Моркови", null, 41, 0.9m, 9.6m, 0.2m, 2.8m, 0, null, false, false, 1.0);
        var cookedCarrots = new FoodMatch(5, "Carrots, cooked, boiled, drained, without salt", "Моркови, варени, отцедени, без сол", null, 35, 0.8m, 8.2m, 0.2m, 3.0m, 0, null, false, false, 1.0);

        FoodMatcher.Rank(cookedCarrots, "моркови", FoodState.Cooked, bulgarian: true)
            .Should().BeGreaterThan(FoodMatcher.Rank(rawCarrots, "моркови", FoodState.Cooked, bulgarian: true));
    }

    [Fact]
    public async Task Cooked_ground_beef_does_not_match_raw_reference_or_packaged_mince()
    {
        // Feedback #18 (run 221): "Изпечена телешка кайма" fell back to ranking after a 0.29 pick on cooked ground beef
        // and matched Reference "Beef, ground, raw" ("Телешка кайма", 332 kcal, 14 g protein) at High confidence.
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.Db.FoodItems.Add(new Plate.Core.Domain.FoodItem
        {
            Name = "Beef, ground, raw", NameBg = "Телешка кайма", Source = Plate.Core.Domain.FoodSource.Reference,
            KcalPer100g = 332, ProteinPer100g = 14, CarbsPer100g = 0, FatPer100g = 30,
        });
        await s.Db.SaveChangesAsync();
        var cooked = await s.Db.FoodItems.SingleAsync(f => f.Name == "Beef, ground, unspecified fat content, cooked");
        var item = new ParsedFoodItem("ground beef, baked", "телешка кайма", 150, FoodState.Cooked, "изпечена", null, new Per100g(254, 26, 0, 16));

        s.MatchDecider.Enabled = false;
        var ranked = (await s.Matcher.ResolveAsync("Изпечена телешка кайма", [item], default)).Single();
        ranked.FoodItemId.Should().Be(cooked.Id);
        ranked.State.Should().Be(FoodState.Cooked);

        s.MatchDecider.Enabled = true;
        s.MatchDecider.Answer = q => StubMatchDecider.First(q, cooked.Id, 0.29m);
        var fallback = (await s.Matcher.ResolveAsync("Изпечена телешка кайма", [item], default)).Single();
        fallback.FoodItemId.Should().Be(cooked.Id);
        fallback.State.Should().Be(FoodState.Cooked);
    }

    [Fact]
    public async Task Same_named_product_does_not_carry_a_raw_generic_past_a_cooked_food()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.Db.FoodItems.AddRange(
            new Plate.Core.Domain.FoodItem
            {
                Name = "Mushrooms, white, raw", NameBg = "Гъби", Source = Plate.Core.Domain.FoodSource.Reference,
                KcalPer100g = 22, ProteinPer100g = 3.1m, CarbsPer100g = 3.3m, FatPer100g = 0.3m,
            },
            new Plate.Core.Domain.FoodItem
            {
                Name = "Гъби", NameBg = "Гъби", Brand = "Тест", Source = Plate.Core.Domain.FoodSource.OpenFoodFacts,
                KcalPer100g = 22, ProteinPer100g = 3.1m, CarbsPer100g = 3.3m, FatPer100g = 0.3m,
            });
        await s.Db.SaveChangesAsync();
        s.MatchDecider.Enabled = false;
        var item = new ParsedFoodItem("mushrooms, stewed", "гъби", 150, FoodState.Cooked, "задушени", null, new Per100g(28, 2.2m, 5.3m, 0.5m));

        var row = (await s.Matcher.ResolveAsync("Задушени гъби", [item], default)).Single();

        row.State.Should().Be(FoodState.Cooked);
        (row.MatchedNameEn ?? row.MatchedName).Should().NotBe("Mushrooms, white, raw");
    }
}
