using FluentAssertions;
using Plate.Core.Nutrition;
using Plate.Core.Text;

namespace Plate.Core.Tests;

public class ParseCorrectionsTests
{
    private static readonly Per100g Chicken = new(120, 22.5m, 0, 2.6m);
    private static readonly SuggestedItem Suggested = new("chicken breast", 200, Chicken, 7);

    private static SavedItem Same(bool included = true) => new(included, "chicken breast", 200, Chicken, 7);

    private static ParseCorrection One(SavedItem saved) => ParseCorrections.PerItem([Suggested], [saved]).Single();

    [Fact]
    public void Saving_what_was_suggested_is_no_correction() =>
        One(Same()).Should().Be(ParseCorrection.None);

    [Fact]
    public void An_unticked_item_is_removed_and_nothing_else_counts() =>
        One(Same(included: false) with { Grams = 50, Description = "rice" }).Should().Be(ParseCorrection.Removed);

    [Theory]
    [InlineData(215, false)]   // 15 g but only 7.5%
    [InlineData(221, true)]    // 21 g and 10.5%
    [InlineData(185, false)]
    [InlineData(150, true)]
    public void Grams_count_when_they_move_more_than_10_percent_and_10_g(decimal grams, bool changed) =>
        One(Same() with { Grams = grams }).HasFlag(ParseCorrection.GramsChanged).Should().Be(changed);

    [Fact]
    public void Small_portions_need_a_10_g_change_too() =>
        ParseCorrections.PerItem([Suggested with { Grams = 20 }], [Same() with { Grams = 28 }]).Single().Should().Be(ParseCorrection.None);

    [Fact]
    public void A_zero_gram_suggestion_counts_any_change_over_10_g() =>
        ParseCorrections.PerItem([Suggested with { Grams = 0 }], [Same() with { Grams = 30 }]).Single().Should().Be(ParseCorrection.GramsChanged);

    [Fact]
    public void Rounding_from_the_number_inputs_is_not_an_edit() =>
        One(Same() with { Per100 = Chicken with { Protein = 22.501m, Fat = 2.6049m } }).Should().Be(ParseCorrection.None);

    [Fact]
    public void Editing_any_per_100_g_value_counts() =>
        One(Same() with { Per100 = Chicken with { Carbs = 3 } }).Should().Be(ParseCorrection.ValuesEdited);

    [Fact]
    public void Description_edits_ignore_case_and_spacing()
    {
        One(Same() with { Description = "  Chicken  Breast " }).Should().Be(ParseCorrection.None);
        One(Same() with { Description = "chicken thigh" }).Should().Be(ParseCorrection.DescriptionEdited);
    }

    [Fact]
    public void A_different_food_is_a_match_change() =>
        One(Same() with { FoodItemId = 8 }).Should().Be(ParseCorrection.MatchChanged);

    [Fact]
    public void A_new_name_that_came_with_a_different_food_is_not_a_description_edit() =>
        One(Same() with { Description = "Chicken thigh, raw", FoodItemId = 8 }).Should().Be(ParseCorrection.MatchChanged);

    [Fact]
    public void Several_edits_combine()
    {
        One(Same() with { Grams = 300, Description = "thigh", Per100 = Chicken with { Carbs = 3 } }).Should()
            .Be(ParseCorrection.GramsChanged | ParseCorrection.DescriptionEdited | ParseCorrection.ValuesEdited);
        One(Same() with { Grams = 300, FoodItemId = null }).Should().Be(ParseCorrection.GramsChanged | ParseCorrection.MatchChanged);
    }

    [Fact]
    public void Items_missing_from_a_tampered_form_count_as_removed_and_extras_are_ignored()
    {
        ParseCorrections.PerItem([Suggested, Suggested], [Same()]).Should().Equal(ParseCorrection.None, ParseCorrection.Removed);
        ParseCorrections.PerItem([Suggested], [Same(), Same() with { Grams = 1 }]).Should().Equal(ParseCorrection.None);
    }

    [Fact]
    public void Overall_combines_every_item() =>
        ParseCorrections.Overall([ParseCorrection.Removed, ParseCorrection.None, ParseCorrection.GramsChanged])
            .Should().Be(ParseCorrection.Removed | ParseCorrection.GramsChanged);

    [Fact]
    public void Answering_the_cooked_or_raw_question_is_state_changed_not_a_wrong_food_or_value_edit()
    {
        var cooked = new Per100g(165, 31, 0, 3.6m);
        var offered = Suggested with { AlternateStateFoodItemId = 9, AlternateStatePer100 = cooked };

        ParseCorrections.PerItem([offered], [new SavedItem(true, "Chicken breast, roasted", 200, cooked, 9)])
            .Single().Should().Be(ParseCorrection.StateChanged);
        ParseCorrections.HasError(ParseCorrection.StateChanged).Should().BeFalse();
        ParseCorrections.HasError(ParseCorrection.StateChanged | ParseCorrection.GramsChanged).Should().BeTrue();
        ParseCorrections.PerItem([offered], [new SavedItem(true, "Chicken breast, roasted", 200, cooked with { Kcal = 180 }, 9)])
            .Single().Should().Be(ParseCorrection.StateChanged | ParseCorrection.ValuesEdited);
    }

    [Fact]
    public void Breakdown_separates_guessed_amounts_stated_amounts_food_errors_and_state_choices()
    {
        var summary = ParseCorrectionBreakdown.Summarize([
            new SavedItemOutcome(ParseCorrection.None, AmountGiven: true),
            new SavedItemOutcome(ParseCorrection.GramsChanged, AmountGiven: false),
            new SavedItemOutcome(ParseCorrection.GramsChanged, AmountGiven: true),
            new SavedItemOutcome(ParseCorrection.MatchChanged | ParseCorrection.ValuesEdited, AmountGiven: true),
            new SavedItemOutcome(ParseCorrection.StateChanged, AmountGiven: true),
            // Legacy run saved before StateChanged existed: MatchChanged + ValuesEdited with ChoseOtherState.
            new SavedItemOutcome(ParseCorrection.MatchChanged | ParseCorrection.ValuesEdited, AmountGiven: true, ChoseOtherState: true),
        ]);

        summary.Should().Be(new ParseCorrectionBreakdown(TotalItems: 6, Untouched: 1, GuessedAmountFixed: 1, StatedAmountFixed: 1, FoodErrors: 1, StateChosen: 2));
    }
}

public class ErrorFingerprintTests
{
    [Fact]
    public void Ids_and_numbers_in_messages_and_paths_do_not_split_one_bug()
    {
        var a = ErrorFingerprint.Of("NullReferenceException", "Entry 123 not found for 9f1c2a3b-1d2e-4f5a-8b9c-0d1e2f3a4b5c", "at Plate.Web.Features.Food.FoodLogService.GetAsync()", "/food/entries/123");
        var b = ErrorFingerprint.Of("NullReferenceException", "Entry 77 not found for 00000000-1111-2222-3333-444444444444", "at Plate.Web.Features.Food.FoodLogService.GetAsync()", "/food/entries/77");

        a.Should().Be(b).And.HaveLength(16);
    }

    [Fact]
    public void Quoted_values_are_ignored() =>
        ErrorFingerprint.Of("FormatException", "Value 'abc' is not valid", null, "/x").Should()
            .Be(ErrorFingerprint.Of("FormatException", "Value 'xyz' is not valid", null, "/x"));

    [Fact]
    public void Different_types_frames_or_pages_are_different_bugs()
    {
        var baseline = ErrorFingerprint.Of("InvalidOperationException", "boom", "at Plate.A.B()", "/food");

        ErrorFingerprint.Of("ArgumentException", "boom", "at Plate.A.B()", "/food").Should().NotBe(baseline);
        ErrorFingerprint.Of("InvalidOperationException", "boom", "at Plate.A.C()", "/food").Should().NotBe(baseline);
        ErrorFingerprint.Of("InvalidOperationException", "boom", "at Plate.A.B()", "/train").Should().NotBe(baseline);
    }

    [Theory]
    [InlineData("/food/entries/123", "/food/entries/{id}")]
    [InlineData("/train/sessions/5/summary", "/train/sessions/{id}/summary")]
    [InlineData("/settings/passkeys/AbC_-x/remove", "/settings/passkeys/AbC_-x/remove")]
    [InlineData("/food?date=2026-10-04", "/food")]
    [InlineData(null, "")]
    public void Path_templates_replace_numeric_segments_and_drop_the_query(string? path, string template) =>
        ErrorFingerprint.PathTemplate(path).Should().Be(template);

    [Fact]
    public void Only_the_first_in_app_frame_counts()
    {
        const string stack = "   at System.Linq.Enumerable.First()\n   at Plate.Web.Features.Food.FoodLogService.GetAsync(Int32 id) in /src/x.cs:line 12\n   at Plate.Web.Controllers.FoodController.Entry()";

        ErrorFingerprint.FirstAppFrame(stack).Should().Be("Plate.Web.Features.Food.FoodLogService.GetAsync(Int32 id)");
        ErrorFingerprint.FirstAppFrame("at render (https://plate.peychev.uk/js/nav.js?v=abc:10:5)").Should().Be("render (/js/nav.js)");
    }
}

public class ParseAgreementTests
{
    private static readonly Per100g Values = new(100, 10, 10, 1);

    private static SavedItem Saved(int? food, decimal grams, bool included = true, string name = "x") => new(included, name, grams, Values, food);

    private static SuggestedItem Fresh(int? food, decimal grams, string name = "x") => new(name, grams, Values, food);

    [Fact]
    public void Items_pair_by_food_whatever_their_order()
    {
        var result = ParseAgreement.Score([Saved(1, 200), Saved(2, 120)], [Fresh(2, 120), Fresh(1, 200)]);

        result.Should().Be(new AgreementResult(2, 2, 2, 0));
    }

    [Fact]
    public void Grams_count_only_within_the_correction_tolerance() =>
        ParseAgreement.Score([Saved(1, 200), Saved(2, 100)], [Fresh(1, 215), Fresh(2, 150)]).Should().Be(new AgreementResult(2, 2, 1, 0));

    [Fact]
    public void Unticked_items_are_not_expected_and_new_items_nobody_saved_are_extra() =>
        ParseAgreement.Score([Saved(1, 200), Saved(3, 50, included: false)], [Fresh(1, 200), Fresh(3, 50), Fresh(4, 10)])
            .Should().Be(new AgreementResult(1, 1, 1, 2));

    [Fact]
    public void AI_estimates_pair_by_name_and_a_different_food_is_a_miss() =>
        ParseAgreement.Score([Saved(null, 100, name: "Баница"), Saved(1, 100)], [Fresh(null, 100, name: "баница"), Fresh(9, 100)])
            .Should().Be(new AgreementResult(2, 1, 1, 1));

    [Fact]
    public void One_fresh_item_answers_only_one_saved_item() =>
        ParseAgreement.Score([Saved(1, 100), Saved(1, 100)], [Fresh(1, 100)]).Should().Be(new AgreementResult(2, 1, 1, 0));

    [Fact]
    public void Results_add_up() =>
        (new AgreementResult(2, 1, 1, 0) + new AgreementResult(3, 3, 2, 1, 2)).Should().Be(new AgreementResult(5, 4, 3, 1, 2));

    // A suggested (food 1), B saved (food 2).
    private static ReplayExpectation Corrected(int? rejected = null) => new(true, true, 2, "B", 150, new Per100g(200, 20, 10, 8), rejected);

    [Fact]
    public void A_corrected_item_expects_the_saved_food_not_the_suggested_one()
    {
        ParseAgreement.Replay([Corrected()], [Fresh(2, 150)]).Agreement.Should().Be(new AgreementResult(1, 1, 1, 0));
        ParseAgreement.Replay([Corrected()], [Fresh(1, 150)]).Agreement.Should().Be(new AgreementResult(1, 0, 0, 1));
    }

    [Fact]
    public void A_rejected_suggestion_picked_again_is_counted_as_a_repeat()
    {
        var again = ParseAgreement.Replay([Corrected(rejected: 1)], [Fresh(1, 150)]);
        again.Agreement.FoodAgreed.Should().Be(0);
        again.RepeatedRejections.Should().Be(1);

        var fixedNow = ParseAgreement.Replay([Corrected(rejected: 1)], [Fresh(2, 150)]);
        fixedNow.Agreement.FoodAgreed.Should().Be(1);
        fixedNow.RepeatedRejections.Should().Be(0);
    }

    [Fact]
    public void A_rejected_food_that_was_kept_anyway_is_no_reference()
    {
        var kept = new ReplayExpectation(true, true, 1, "A", 150, Values, RejectedFoodItemId: 1);

        var score = ParseAgreement.Replay([kept], [Fresh(1, 150)]);

        score.Agreement.Should().Be(new AgreementResult(0, 0, 0, 0, 1));
        score.RepeatedRejections.Should().Be(1);
    }

    [Fact]
    public void A_removed_item_is_not_expected_and_finding_it_again_is_extra()
    {
        var removed = new ReplayExpectation(false, true, 3, "C", 50, Values);

        ParseAgreement.Replay([Corrected(), removed], [Fresh(2, 150), Fresh(3, 50)]).Agreement.Should().Be(new AgreementResult(1, 1, 1, 1));
    }

    [Fact]
    public void A_saved_AI_estimate_pairs_by_its_saved_name()
    {
        var estimate = new ReplayExpectation(true, true, null, "Закуска с лютеница", 90, new Per100g(233, 7, 30, 9));

        ParseAgreement.Replay([estimate], [Fresh(null, 90, name: "закуска с  лютеница")]).Agreement.Should().Be(new AgreementResult(1, 1, 1, 0));
        ParseAgreement.Replay([estimate], [Fresh(7, 90)]).Agreement.Should().Be(new AgreementResult(1, 0, 0, 1));
    }

    [Fact]
    public void An_unrecorded_food_is_unknown_and_accounts_for_one_unpaired_item()
    {
        var unrecorded = new ReplayExpectation(true, false, null, "", 100, null);

        var score = ParseAgreement.Replay([Corrected(), unrecorded], [Fresh(2, 150), Fresh(5, 100), Fresh(6, 20)]);

        score.Agreement.Should().Be(new AgreementResult(1, 1, 1, 1, 1));
        score.Saved.Should().BeNull("one saved item has no recorded values");
    }

    [Fact]
    public void Nutrients_compare_the_saved_grams_and_values_with_the_replay()
    {
        var removed = new ReplayExpectation(false, true, 3, "C", 500, Values);

        var score = ParseAgreement.Replay([Corrected(), removed], [new SuggestedItem("B", 100, new Per100g(200, 20, 10, 8), 2)]);

        score.Saved.Should().Be(new MealNutrients(300, 30, 15, 12), "150 g at 200 kcal, 20 g protein, 10 g carbs and 8 g fat per 100 g; unticked items don't count");
        score.Fresh.Should().Be(new MealNutrients(200, 20, 10, 8));
    }

    [Fact]
    public void Another_database_row_of_the_same_food_agrees()
    {
        var banana = new Per100g(89, 1.1m, 22.8m, 0.3m);
        var saved = new ReplayExpectation(true, true, 474, "banana", 120, banana, FoodName: "Bananas, raw");

        ParseAgreement.Replay([saved], [new SuggestedItem("Bananas, raw", 120, new Per100g(88, 1.1m, 22.5m, 0.3m), 8256, "Bananas, raw")])
            .Agreement.Should().Be(new AgreementResult(1, 1, 1, 0));
        ParseAgreement.Replay([saved], [new SuggestedItem("Banana chips", 120, new Per100g(519, 2.3m, 58, 34), 9000, "Banana chips")])
            .Agreement.FoodAgreed.Should().Be(0);
    }

    [Theory]
    [InlineData("Bananas, raw", "Banana", true)]
    [InlineData("Grapes, green, seedless, raw", "Grapes, green (European type, such as Thompson seedless), raw", true)]
    [InlineData("Cherries, sweet", "Cherry", true)]
    [InlineData("Tomatoes, red", "Tomato", true)]
    [InlineData("Cheese, cottage, lowfat, 2% milkfat", "Cottage cheese, full fat", false)]
    public void Equivalence_needs_the_same_main_word(string a, string b, bool same) =>
        FoodEquivalence.Same(a, Values, b, Values).Should().Be(same);

    [Fact]
    public void Lowfat_and_full_fat_are_different_foods() =>
        FoodEquivalence.Same("Cheese, cottage, lowfat, 2% milkfat", new Per100g(84, 11, 4.3m, 2.3m), "Cheese, cottage, full fat", new Per100g(98, 11, 3.4m, 4.3m))
            .Should().BeFalse();

    [Fact]
    public void An_entry_logged_after_the_confirm_backs_up_a_new_item_and_counts_in_the_saved_meal()
    {
        // The user unticked a wrong row and logged the pastry by hand; the replay finds the pastry.
        var wrong = new ReplayExpectation(false, true, 7336, "SUBWAY steak sandwich", 150, new Per100g(200, 10, 20, 8));
        var kefir = new ReplayExpectation(true, true, 10821, "Кефир", 1000, new Per100g(51, 3.2m, 4.5m, 2.2m));
        var pastry = new Per100g(233, 7.6m, 23.3m, 11.9m);
        LaterEntry[] later = [new(11843, "Savoury pastry, Lidl bakery", "Закуска", 90, pastry), new(55, "Coffee", "Кафе", 200, new Per100g(2, 0.1m, 0, 0))];

        var score = ParseAgreement.Replay([wrong, kefir], [new SuggestedItem("Kefir", 1000, kefir.Per100!, 10821), new SuggestedItem("Pastry", 90, pastry, 11843)], later);

        score.Agreement.Should().Be(new AgreementResult(1, 1, 1, 0, 0, LoggedLater: 1));
        score.Saved.Should().Be(score.Fresh, "the pastry logged by hand is part of the saved meal; the coffee was never expected");
    }

    [Fact]
    public void Nutrient_differences_are_summarized_over_meals_with_known_values()
    {
        var summary = NutrientAgreement.Summarize([
            (new MealNutrients(300, 30, 15, 12), new MealNutrients(200, 20, 10, 8)),
            (new MealNutrients(500, 40, 50, 10), new MealNutrients(560, 40, 60, 10)),
            (new MealNutrients(400, 10, 10, 10), new MealNutrients(400, 10, 10, 10)),
            (null, new MealNutrients(999, 9, 9, 9)),
        ]);

        summary.Should().Be(new NutrientAgreement(3, 53.3m, 60, -13.3m, 3.3m, 5, 1.3m));
        NutrientAgreement.Summarize([]).Meals.Should().Be(0);
    }
}

public class ParseRepeatsTests
{
    private static readonly DateTimeOffset Confirmed = new(2026, 11, 20, 19, 42, 0, TimeSpan.Zero);

    [Fact]
    public void The_same_meal_typed_again_soon_after_replaces_the_one_left_with_unticked_rows()
    {
        // Runs 20 and 21: the second typed 146 minutes later, the first left with its pastries unticked.
        const string first = "Закуска с лютеница и сирене от лидл\nЗакуска пица от лидл\nБутерка с шоколад от лидл\n1 литър 2.2% кефир";
        const string second = "закуска с лютеница и сирене лидл\nзакуска пица лидл";

        ParseRepeats.Supersedes(Confirmed, first, false, Confirmed.AddMinutes(146), second).Should().BeTrue();
        ParseRepeats.Supersedes(Confirmed, first, true, Confirmed.AddMinutes(146), second).Should().BeFalse("a meal accepted as parsed was eaten");
        ParseRepeats.Supersedes(Confirmed, first, false, Confirmed.AddHours(4), second).Should().BeFalse("too long after");
        ParseRepeats.Supersedes(Confirmed, "200g cottage cheese", false, Confirmed.AddMinutes(30), "кафе с мляко").Should().BeFalse("other words");
    }
}

public class ModelAccuracyTests
{
    [Fact]
    public void No_runs_give_no_figures() =>
        ModelAccuracy.Summarize([]).Should().BeEmpty();

    [Fact]
    public void Corrections_count_against_saved_parses_and_ratings_against_all()
    {
        var runs = Enumerable.Range(0, 20).Select(n => new RunOutcome("a", Confirmed: n < 10, Corrected: n < 3, RatedDown: n == 15)).ToList();

        var stats = ModelAccuracy.Summarize(runs)["a"];

        stats.Should().Be(new ModelStats("a", 20, 10, 0.3m, 0.05m, true));
    }

    [Fact]
    public void Runs_never_saved_have_no_correction_rate() =>
        ModelAccuracy.Summarize([new RunOutcome("a", false, false, true)])["a"].Should().Be(new ModelStats("a", 1, 0, null, 1m, false));

    [Fact]
    public void Each_model_is_counted_on_its_own_and_fewer_than_20_runs_is_not_enough()
    {
        var stats = ModelAccuracy.Summarize([.. Enumerable.Repeat(new RunOutcome("a", true, false, false), 19), new RunOutcome("b", true, true, false)]);

        stats["a"].Enough.Should().BeFalse();
        (stats["b"].Runs, stats["b"].CorrectionRate).Should().Be((1, 1m));
    }
}
