using FluentAssertions;
using Plate.Core.Admin;

namespace Plate.Core.Tests.Admin;

/// <summary>How often meals were corrected before and after a model was changed (SPEC 12, AI).</summary>
public class ModelChangesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset Ago(double days) => Now.AddDays(-days);

    private static SettingChange Model(double daysAgo, string from, string to) => new(Ago(daysAgo), "model", from, to);

    /// <summary>This many saved at one time, the first of them corrected.</summary>
    private static IEnumerable<SavedOutcome> Saved(double daysAgo, int count, int corrected = 0) => Enumerable.Range(0, count).Select(i => new SavedOutcome(Ago(daysAgo), i < corrected));

    private static List<ModelChange> Compare(IEnumerable<SettingChange> changes, params IEnumerable<SavedOutcome>[] saved) => ModelChanges.Compare(changes, [], [.. saved.SelectMany(s => s)], Now);

    [Fact]
    public void Both_sides_are_counted_and_the_moment_of_the_change_belongs_to_after()
    {
        var change = Compare([Model(10, "a", "b")], Saved(12, 20, 10), Saved(10, 1, 1), Saved(4, 24, 4)).Should().ContainSingle().Subject;

        (change.Before, change.After).Should().Be((new ChangeSide(20, 10), new ChangeSide(25, 5)));
        (change.Before.Rate, change.After.Rate).Should().Be((0.5m, 0.2m));
    }

    [Fact]
    public void Under_twenty_there_is_no_rate()
    {
        var change = Compare([Model(10, "a", "b")], Saved(12, 19, 19), Saved(4, 20)).Single();

        change.Before.Should().Be(new ChangeSide(19, 19));
        (change.Before.Rate, change.After.Rate).Should().Be((null, 0m));
    }

    [Fact]
    public void A_side_is_at_most_thirty_days_and_ends_at_the_next_change()
    {
        var changes = Compare([Model(50, "a", "b"), Model(40, "b", "c")], Saved(81, 5), Saved(79, 3), Saved(45, 2), Saved(11, 4), Saved(9, 7));

        changes.Select(c => (c.Parts.Single().To, c.Before.Saved, c.After.Saved)).Should().Equal([("c", 2, 4), ("b", 3, 2)], "the newest is first");
    }

    [Fact]
    public void Changes_with_nothing_saved_between_them_are_one()
    {
        var change = Compare([Model(10, "a", "b"), new(Ago(9.9), "effort", "low", "high"), Model(9.8, "b", "c")], Saved(12, 3), Saved(5, 4)).Should().ContainSingle().Subject;

        change.At.Should().Be(Ago(9.8));
        change.Parts.Select(p => (p.Setting, p.From, p.To)).Should().Equal(("model", "a", "c"), ("effort", "low", "high"));
        (change.Before.Saved, change.After.Saved).Should().Be((3, 4));
    }

    [Fact]
    public void One_taken_back_before_anything_was_saved_is_not_there_and_ends_no_side()
    {
        var changes = Compare([Model(20, "a", "b"), Model(10, "b", "c"), Model(9.9, "c", "b")], Saved(25, 2), Saved(15, 3), Saved(5, 4));

        changes.Select(c => (c.Parts.Single().To, c.Before.Saved, c.After.Saved)).Should().Equal(("b", 2, 7));
        Compare([Model(10, "a", "a")], Saved(5, 4)).Should().BeEmpty("the same model picked again changes nothing");
    }

    [Fact]
    public void Another_setting_taken_back_doesnt_move_the_change()
    {
        var change = Compare([Model(20, "a", "b"), new(Ago(10), "effort", "low", "high"), new(Ago(9), "effort", "high", "low")], Saved(45, 3), Saved(5, 4)).Should().ContainSingle().Subject;

        change.At.Should().Be(Ago(20));
        change.Parts.Select(p => p.Setting).Should().Equal("model");
        (change.Before.Saved, change.After.Saved).Should().Be((3, 4));
    }

    [Fact]
    public void Another_model_taken_back_doesnt_move_the_change_to_the_one_before_it()
    {
        var change = Compare([Model(29, "a", "b"), Model(2, "b", "c"), Model(1, "c", "b")], Saved(35, 3), Saved(0.5, 4)).Should().ContainSingle().Subject;

        change.Parts.Should().Equal(Model(29, "a", "b"));
        (change.At, change.Before.Saved, change.After.Saved).Should().Be((Ago(29), 3, 4));
        Compare([Model(5, "a", "b"), Model(4, "b", "c"), Model(3, "c", "d"), Model(2, "d", "b"), Model(1, "b", "e")]).Single().Parts.Should().Equal(Model(1, "a", "e"));
        Compare([Model(5, "a", "b"), Model(4, "b", "c"), Model(3, "c", "a")]).Should().BeEmpty();
    }

    [Fact]
    public void One_taken_back_after_something_was_saved_is_two_changes()
    {
        Compare([Model(10, "a", "b"), Model(8, "b", "a")], Saved(12, 5), Saved(9, 1), Saved(5, 6)).Select(c => (c.Before.Saved, c.After.Saved)).Should().Equal((1, 6), (5, 1));
    }

    [Fact]
    public void The_other_settings_that_changed_in_the_time_compared_are_named_once()
    {
        (string, SettingChange) Other(double daysAgo, string name, string to = "y") => (name, new(Ago(daysAgo), "model", "x", to));

        var change = ModelChanges.Compare([Model(20, "a", "b")], [Other(55, "Too early"), Other(30, "Food matcher"), Other(10, "Food matcher"), Other(5, "Food estimator"), Other(4, "Meal photos", "x"), Other(3, "Voice"), Undone(2.9, "Voice")], [.. Saved(20, 1), .. Saved(6, 1)], Now).Single();

        change.Others.Should().Equal(["Food matcher", "Food estimator"], "one picked again or taken back at once changed nothing");

        static (string, SettingChange) Undone(double daysAgo, string name) => (name, new(Ago(daysAgo), "model", "y", "x"));
    }

    [Fact]
    public void The_same_one_picked_again_later_doesnt_move_the_change()
    {
        var change = Compare([Model(29, "a", "b"), Model(1, "b", "b")], Saved(35, 1)).Should().ContainSingle().Subject;

        (change.At, change.Before.Saved, change.After.Saved).Should().Be((Ago(29), 1, 0));
    }
}
