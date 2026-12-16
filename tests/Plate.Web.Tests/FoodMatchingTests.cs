using System.Net;
using FluentAssertions;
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
    [InlineData("sushi", "суши")]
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
    public async Task A_jev_pick_replaces_ranks_top_choice()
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
        var expected = FoodMatcher.Shortlist(await s.Foods.SearchAsync("chicken breast", 50, 0.3, default));
        shortlist.Select(c => c.Id).Should().Equal(expected.Select(c => c.Id), "the options are the plain trigram top 50, in that order");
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
        // Matchbench c87: three deciders said "none" for суши below 0.9, and the ranking's pears (круши) stood.
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Answer = q => StubMatchDecider.First(q, null, 0.6m);
        var item = Parsed("sushi", 200, FoodState.NotApplicable) with { NameOriginal = "суши" };
        var inspection = new List<RankingInspection>();

        var row = (await s.Matcher.ResolveAsync("суши сет", [item], default, inspectRanking: inspection)).Single();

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
        // Feedback #4: "голям дюнер" became the BIM "Пилешко месо за дюнер" as Database after Jev's unsure "none".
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
}
