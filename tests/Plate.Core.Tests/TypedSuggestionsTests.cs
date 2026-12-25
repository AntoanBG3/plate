using FluentAssertions;
using Plate.Core.Domain;
using Plate.Core.Nutrition;

namespace Plate.Core.Tests;

public class TypedSuggestionsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 17);
    private static readonly Dictionary<int, IReadOnlyCollection<string>> NoPhrases = [];

    private int _id;

    private IEnumerable<RecentUse> Uses(int? food, string name, Meal meal, int times, int daysAgo = 1, decimal grams = 100) =>
        Enumerable.Range(0, times).Select(i =>
            new RecentUse(++_id, food, name, meal, Today.AddDays(-daysAgo), Now.AddDays(-daysAgo).AddMinutes(i), grams));

    private static string Name(IEnumerable<RecentUse> uses, RecentGroup g) => uses.Single(u => u.EntryId == g.LastEntryId).Description;

    [Theory]
    [InlineData("Свинско филе", "свинско филе")]
    [InlineData("  свинско   филе ", "свинско филе")]
    [InlineData("свинско филе 193 г", "свинско филе")]
    [InlineData("200г кисело мляко", "кисело мляко")]
    [InlineData("мляко 2%", "мляко 2%")]
    [InlineData("Christmas cookie", "christmas cookie")]
    public void One_food_gives_its_key(string text, string key) =>
        TypedSuggestions.Key(text).Should().Be(key);

    [Theory]
    [InlineData("ориз, пиле")]
    [InlineData("пилешки гърди\nориз")]
    [InlineData("eggs; toast")]
    [InlineData("toast + jam")]
    [InlineData("3 яйца")]
    [InlineData("2 бр. банани")]
    [InlineData("банани 2 бр")]
    [InlineData("яйца 3 бр.")]
    [InlineData("½ avocado")]
    [InlineData("свинско филе 193")]
    [InlineData("с")]
    [InlineData("200 g")]
    [InlineData("")]
    [InlineData(null)]
    public void A_list_a_count_or_an_unread_number_gives_no_key(string? text) =>
        TypedSuggestions.Key(text).Should().BeNull();

    [Theory]
    [InlineData("свинско филе", "свинско филе", true)]
    [InlineData("свинско ф", "свинско филе", true)]
    [InlineData("филе свин", "свинско филе", true)]
    [InlineData("свин", "свинско филе", true)]
    [InlineData("пилешко", "свинско филе", false)]
    [InlineData("свинско филе печено", "свинско филе", false)]
    [InlineData("иле", "свинско филе", false)]
    public void Every_typed_word_starts_a_word_of_the_name(string typed, string candidate, bool matches) =>
        TypedSuggestions.Matches(typed, candidate).Should().Be(matches);

    [Theory]
    [InlineData("200 г кисело мляко", 200)]
    [InlineData("200г кисело мляко", 200)]
    [InlineData("свинско филе 193g", 193)]
    [InlineData("свинско филе 193 гр.", 193)]
    [InlineData("ориз 0,3 кг", 300)]
    [InlineData("мляко 400 мл", 400)]
    [InlineData("1.5 l water", 1500)]
    public void A_weight_or_volume_before_or_after_the_food_is_read(string text, decimal amount) =>
        TypedSuggestions.Amount(text).Should().Be(amount);

    [Theory]
    [InlineData("свинско филе")]
    [InlineData("свинско филе 193")]
    [InlineData("3 яйца")]
    [InlineData("2 бр банани")]
    [InlineData("мляко 2%")]
    [InlineData("4 кг ориз")]
    [InlineData("0 g rice")]
    [InlineData("200g")]
    public void A_count_a_bare_number_or_an_impossible_amount_is_not_read(string text) =>
        TypedSuggestions.Amount(text).Should().BeNull();

    [Fact]
    public void A_food_matches_by_its_entry_names_or_the_words_typed_for_it()
    {
        // Cher's pork: the entry is named after the database food, the words typed for it are a usual-food phrase.
        var uses = Uses(8177, "Pork loin tenderloin lean", Meal.Dinner, 2)
            .Concat(Uses(null, "Christmas cookie", Meal.Snack, 1))
            .Concat(Uses(42, "Пилешко филе", Meal.Lunch, 1)).ToList();
        var phrases = new Dictionary<int, IReadOnlyCollection<string>> { [8177] = ["свинско филе"] };

        TypedSuggestions.For(uses, phrases, "свинско", Meal.Dinner, Today).Select(g => Name(uses, g)).Should().Equal("Pork loin tenderloin lean");
        TypedSuggestions.For(uses, phrases, "pork loin", Meal.Dinner, Today).Select(g => Name(uses, g)).Should().Equal("Pork loin tenderloin lean");
        TypedSuggestions.For(uses, phrases, "christmas", Meal.Dinner, Today).Select(g => Name(uses, g)).Should().Equal("Christmas cookie");
        TypedSuggestions.For(uses, phrases, "филе", Meal.Dinner, Today).Select(g => Name(uses, g))
            .Should().Equal("Pork loin tenderloin lean", "Пилешко филе");
        TypedSuggestions.For(uses, NoPhrases, "свинско", Meal.Dinner, Today).Should().BeEmpty();
    }

    [Fact]
    public void An_exact_name_comes_first_then_the_recent_order()
    {
        var uses = Uses(1, "Кисело мляко с плодове", Meal.Breakfast, 5)
            .Concat(Uses(2, "Кисело мляко", Meal.Dinner, 1))
            .Concat(Uses(3, "Кисело мляко 2%", Meal.Breakfast, 2)).ToList();

        TypedSuggestions.For(uses, NoPhrases, "кисело мляко", Meal.Breakfast, Today).Select(g => Name(uses, g))
            .Should().Equal("Кисело мляко", "Кисело мляко с плодове", "Кисело мляко 2%");
        TypedSuggestions.For(uses, NoPhrases, "кисело", Meal.Breakfast, Today).Select(g => Name(uses, g))
            .Should().Equal("Кисело мляко с плодове", "Кисело мляко 2%", "Кисело мляко");
    }

    [Fact]
    public void It_keeps_90_days_skips_quick_entries_shows_five_and_groups_like_recent()
    {
        var uses = Uses(1, "Ябълка стара", Meal.Lunch, 1, daysAgo: 91)
            .Concat(Uses(2, "Ябълка", Meal.Lunch, 1, daysAgo: 90))
            .Concat(Uses(null, "Ябълков пай", Meal.Lunch, 1, grams: 0))
            .Concat(Uses(null, "Ябълков сок", Meal.Lunch, 1, daysAgo: 2)).Concat(Uses(null, "ябълков сок", Meal.Lunch, 1))
            .Concat(Enumerable.Range(10, 6).SelectMany(n => Uses(n, $"Ябълка {n}", Meal.Lunch, 1, daysAgo: 100)))
            .ToList();

        var found = TypedSuggestions.For(uses, NoPhrases, "ябъл", Meal.Lunch, Today);

        found.Select(g => (Name(uses, g), g.Times)).Should().Equal(("ябълков сок", 2), ("Ябълка", 1));
        TypedSuggestions.For(Enumerable.Range(10, 8).SelectMany(n => Uses(n, $"Ябълка {n}", Meal.Lunch, 1)).ToList(), NoPhrases, "ябълка", Meal.Lunch, Today)
            .Should().HaveCount(TypedSuggestions.Count);
    }
}
