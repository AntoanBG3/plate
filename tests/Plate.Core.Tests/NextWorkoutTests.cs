using FluentAssertions;
using Plate.Core.Training;

namespace Plate.Core.Tests;

public class NextWorkoutTests
{
    private static readonly TemplateOrder[] Templates = [new(10, 0), new(20, 1), new(30, 2)];

    [Fact]
    public void No_templates_returns_null() =>
        NextWorkout.Pick([], lastCompletedTemplateId: 10).Should().BeNull();

    [Fact]
    public void No_history_returns_first_in_sort_order() =>
        NextWorkout.Pick([new(30, 2), new(10, 0), new(20, 1)], null).Should().Be(10);

    [Fact]
    public void Returns_template_after_last_completed() =>
        NextWorkout.Pick(Templates, 10).Should().Be(20);

    [Fact]
    public void Wraps_around_after_last_template() =>
        NextWorkout.Pick(Templates, 30).Should().Be(10);

    [Fact]
    public void Archived_or_unknown_last_template_falls_back_to_first() =>
        NextWorkout.Pick(Templates, 99).Should().Be(10);

    [Fact]
    public void Single_template_repeats() =>
        NextWorkout.Pick([new(10, 0)], 10).Should().Be(10);

    [Fact]
    public void Consistent_weekday_pattern_wins_over_sequential_rotation()
    {
        // Today is Friday (2026-10-16); last workout was Monday Push (10), user skipped Wednesday Pull (20),
        // and normally does Legs (30) on Fridays.
        var today = new DateOnly(2026, 10, 16);
        CompletedTemplateSession[] history =
        [
            new(10, new DateOnly(2026, 10, 12)), // Mon
            new(30, new DateOnly(2026, 10, 9)),  // Fri
            new(30, new DateOnly(2026, 10, 2)),  // Fri
        ];

        NextWorkout.Pick(Templates, lastCompletedTemplateId: 10, today, history).Should().Be(30);
    }

    [Fact]
    public void Single_weekday_session_is_not_enough_and_falls_back_to_rotation()
    {
        var today = new DateOnly(2026, 10, 16); // Fri
        CompletedTemplateSession[] history =
        [
            new(10, new DateOnly(2026, 10, 12)), // Mon
            new(30, new DateOnly(2026, 10, 9)),  // Fri (only once)
        ];

        NextWorkout.Pick(Templates, lastCompletedTemplateId: 10, today, history).Should().Be(20);
    }

    [Fact]
    public void Alternating_split_on_same_weekday_falls_back_to_rotation()
    {
        // Two-day A/B split trained Mon/Wed/Fri alternates A and B on Mondays (2 vs 2, not >50%).
        var today = new DateOnly(2026, 10, 19); // Mon
        TemplateOrder[] twoDay = [new(10, 0), new(20, 1)];
        CompletedTemplateSession[] history =
        [
            new(10, new DateOnly(2026, 10, 16)), // Fri
            new(10, new DateOnly(2026, 10, 12)), // Mon
            new(20, new DateOnly(2026, 10, 5)),  // Mon
            new(10, new DateOnly(2026, 9, 28)),  // Mon
            new(20, new DateOnly(2026, 9, 21)),  // Mon
        ];

        // Rotation gives 20 after 10. The most recent Monday was 10, so a tie that won would give 10.
        NextWorkout.Pick(twoDay, lastCompletedTemplateId: 10, today, history).Should().Be(20);
    }

    [Fact]
    public void Switching_splits_adapts_within_recent_four_week_window()
    {
        var today = new DateOnly(2026, 11, 9); // Mon
        CompletedTemplateSession[] history =
        [
            // Switched Mondays from 10 to 20 three weeks ago: 3 of last 4 Mondays are 20.
            new(20, new DateOnly(2026, 11, 2)),
            new(20, new DateOnly(2026, 10, 26)),
            new(20, new DateOnly(2026, 10, 19)),
            new(10, new DateOnly(2026, 10, 12)),
            new(10, new DateOnly(2026, 10, 5)),
            new(10, new DateOnly(2026, 9, 28)),
        ];

        NextWorkout.Pick(Templates, lastCompletedTemplateId: 30, today, history).Should().Be(20);
    }

    [Fact]
    public void Already_completed_weekday_template_today_falls_back_to_rotation()
    {
        var today = new DateOnly(2026, 10, 16); // Fri
        CompletedTemplateSession[] history =
        [
            new(30, today),                      // Already did Friday's Legs today
            new(30, new DateOnly(2026, 10, 9)),  // Fri
            new(30, new DateOnly(2026, 10, 2)),  // Fri
        ];

        NextWorkout.Pick(Templates, lastCompletedTemplateId: 30, today, history).Should().Be(10);
    }

    [Fact]
    public void Archived_and_old_sessions_are_ignored_for_weekday_detection()
    {
        var today = new DateOnly(2026, 10, 16); // Fri
        CompletedTemplateSession[] history =
        [
            new(99, new DateOnly(2026, 10, 9)),  // Archived template
            new(99, new DateOnly(2026, 10, 2)),  // Archived template
            new(30, new DateOnly(2026, 7, 10)),  // Older than 84 days
            new(30, new DateOnly(2026, 7, 3)),   // Older than 84 days
        ];

        NextWorkout.Pick(Templates, lastCompletedTemplateId: 10, today, history).Should().Be(20);
    }
}
