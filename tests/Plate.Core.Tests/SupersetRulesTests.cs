using FluentAssertions;
using Plate.Core.Training;

namespace Plate.Core.Tests;

public class SupersetRulesTests
{
    [Fact]
    public void Group_merges_contiguous_runs_and_treats_singletons_as_plain()
    {
        var items = new[]
        {
            new OrderedExercise(1, null),
            new OrderedExercise(2, 1),
            new OrderedExercise(3, 1),
            new OrderedExercise(4, 2), // singleton (e.g. partner was soft-deleted)
            new OrderedExercise(5, 3),
            new OrderedExercise(6, 3),
            new OrderedExercise(7, 3),
        };

        var blocks = SupersetRules.Group(items, e => e.SupersetGroup);

        blocks.Should().HaveCount(4);
        blocks[0].IsSuperset.Should().BeFalse();
        blocks[0].Items.Select(e => e.Id).Should().Equal(1);
        blocks[1].IsSuperset.Should().BeTrue();
        blocks[1].Group.Should().Be(1);
        blocks[1].Items.Select(e => e.Id).Should().Equal(2, 3);
        blocks[2].IsSuperset.Should().BeFalse();
        blocks[2].Group.Should().BeNull();
        blocks[2].Items.Select(e => e.Id).Should().Equal(4);
        blocks[3].IsSuperset.Should().BeTrue();
        blocks[3].Group.Should().Be(3);
        blocks[3].Items.Select(e => e.Id).Should().Equal(5, 6, 7);
    }

    [Fact]
    public void Link_with_next_pairs_two_plain_exercises_and_chains_a_third()
    {
        var list = new[]
        {
            new OrderedExercise(10, null),
            new OrderedExercise(20, null),
            new OrderedExercise(30, null),
        };

        var paired = SupersetRules.LinkWithNext(list, 10, nextUnusedGroupId: 1);
        paired.Should().Equal(
            new OrderedExercise(10, 1),
            new OrderedExercise(20, 1),
            new OrderedExercise(30, null));

        var triset = SupersetRules.LinkWithNext(paired, 20, nextUnusedGroupId: 2);
        triset.Should().Equal(
            new OrderedExercise(10, 1),
            new OrderedExercise(20, 1),
            new OrderedExercise(30, 1));
    }

    [Fact]
    public void Link_with_next_merges_two_adjacent_supersets()
    {
        var list = new[]
        {
            new OrderedExercise(1, 1),
            new OrderedExercise(2, 1),
            new OrderedExercise(3, 2),
            new OrderedExercise(4, 2),
        };

        var merged = SupersetRules.LinkWithNext(list, 2, nextUnusedGroupId: 3);

        merged.Select(e => e.SupersetGroup).Should().Equal(1, 1, 1, 1);
    }

    [Fact]
    public void Unlink_dissolves_a_pair_and_preserves_remaining_pair_when_unlinking_middle_of_triset()
    {
        var pair = new[] { new OrderedExercise(1, 1), new OrderedExercise(2, 1) };
        SupersetRules.Unlink(pair, 1, nextUnusedGroupId: 2).Should().Equal(
            new OrderedExercise(1, null),
            new OrderedExercise(2, null));

        var triset = new[] { new OrderedExercise(1, 1), new OrderedExercise(2, 1), new OrderedExercise(3, 1) };
        SupersetRules.Unlink(triset, 2, nextUnusedGroupId: 2).Should().Equal(
            new OrderedExercise(1, 1),
            new OrderedExercise(3, 1),
            new OrderedExercise(2, null));
    }

    [Fact]
    public void Move_swaps_inside_superset_and_moves_whole_block_across_boundaries()
    {
        var list = new[]
        {
            new OrderedExercise(1, null),
            new OrderedExercise(2, 1),
            new OrderedExercise(3, 1),
            new OrderedExercise(4, null),
        };

        // Inside superset: 2 moves down past 3.
        var (inner, movedInner) = SupersetRules.Move(list, 2, +1);
        movedInner.Should().BeTrue();
        inner.Select(e => e.Id).Should().Equal(1, 3, 2, 4);

        // At top boundary of superset: 2 moves up -> whole [2, 3] block moves above 1.
        var (blockUp, movedUp) = SupersetRules.Move(list, 2, -1);
        movedUp.Should().BeTrue();
        blockUp.Select(e => e.Id).Should().Equal(2, 3, 1, 4);

        // At bottom boundary of superset: 3 moves down -> whole [2, 3] block moves below 4.
        var (blockDown, movedDown) = SupersetRules.Move(list, 3, +1);
        movedDown.Should().BeTrue();
        blockDown.Select(e => e.Id).Should().Equal(1, 4, 2, 3);

        // Standalone 1 moving down jumps over whole superset block [2, 3].
        var (standaloneDown, movedStandalone) = SupersetRules.Move(list, 1, +1);
        movedStandalone.Should().BeTrue();
        standaloneDown.Select(e => e.Id).Should().Equal(2, 3, 1, 4);
    }

    [Fact]
    public void Normalize_splits_non_contiguous_runs_after_free_reorder()
    {
        var draggedApart = new[]
        {
            new OrderedExercise(1, 1),
            new OrderedExercise(9, null),
            new OrderedExercise(2, 1),
        };

        SupersetRules.Normalize(draggedApart, nextUnusedGroupId: 2).Should().Equal(
            new OrderedExercise(1, null),
            new OrderedExercise(9, null),
            new OrderedExercise(2, null));

        var splitFour = new[]
        {
            new OrderedExercise(1, 1),
            new OrderedExercise(2, 1),
            new OrderedExercise(9, null),
            new OrderedExercise(3, 1),
            new OrderedExercise(4, 1),
        };

        SupersetRules.Normalize(splitFour, nextUnusedGroupId: 2).Should().Equal(
            new OrderedExercise(1, 1),
            new OrderedExercise(2, 1),
            new OrderedExercise(9, null),
            new OrderedExercise(3, 2),
            new OrderedExercise(4, 2));
    }

    [Fact]
    public void After_swap_with_logged_sets_keeps_partial_outside_and_puts_replacement_in_superset()
    {
        var list = new[]
        {
            new OrderedExercise(1, null),
            new OrderedExercise(2, 1),
            new OrderedExercise(3, 1),
            new OrderedExercise(4, null),
        };

        var swapped = SupersetRules.AfterSwapWithLoggedSets(list, oldExerciseId: 3, replacementExerciseId: 30);

        swapped.Should().Equal(
            new OrderedExercise(1, null),
            new OrderedExercise(3, null),
            new OrderedExercise(2, 1),
            new OrderedExercise(30, 1),
            new OrderedExercise(4, null));

        // Outside a superset: replacement stays right after the old exercise.
        var plainSwapped = SupersetRules.AfterSwapWithLoggedSets(list, oldExerciseId: 1, replacementExerciseId: 10);
        plainSwapped.Select(e => e.Id).Should().Equal(1, 10, 2, 3, 4);
    }

    [Fact]
    public void Next_working_set_alternates_round_robin_and_handles_uneven_set_counts()
    {
        var block = new[]
        {
            new SessionSlot(1, 1, WorkingSets: 4, LoggedWorking: 0, WarmupSlots: 0, LoggedWarmups: 0, RestSeconds: 90),
            new SessionSlot(2, 1, WorkingSets: 2, LoggedWorking: 0, WarmupSlots: 0, LoggedWarmups: 0, RestSeconds: 120),
        };

        var order = new List<(int Ex, int Set)>();
        while (SupersetRules.NextWorkingSet(block) is { } next)
        {
            order.Add((next.ExerciseId, next.SetIndex));
            var idx = block[0].Id == next.ExerciseId ? 0 : 1;
            block[idx] = block[idx] with { LoggedWorking = block[idx].LoggedWorking + 1 };
        }

        order.Should().Equal((1, 0), (2, 0), (1, 1), (2, 1), (1, 2), (1, 3));
    }

    [Fact]
    public void Rest_skips_mid_round_and_uses_longest_participant_rest_at_end_of_round()
    {
        static SessionSlot[] State(int aLogged, int bLogged, int aRest = 90, int bRest = 120, int aPlanned = 3, int bPlanned = 2) =>
        [
            new(1, 1, aPlanned, aLogged, 0, 0, aRest),
            new(2, 1, bPlanned, bLogged, 0, 0, bRest),
        ];

        // A1 logged (B1 still unlogged in round 1) -> skip rest.
        SupersetRules.RestAfterWorkingSet(State(1, 0), loggedExerciseId: 1).Should().Be(0);
        // B1 logged (round 1 complete) -> max(90, 120) = 120.
        SupersetRules.RestAfterWorkingSet(State(1, 1), loggedExerciseId: 2).Should().Be(120);
        // A2 logged (B2 still unlogged in round 2) -> skip rest.
        SupersetRules.RestAfterWorkingSet(State(2, 1), loggedExerciseId: 1).Should().Be(0);
        // B2 logged (round 2 complete) -> 120.
        SupersetRules.RestAfterWorkingSet(State(2, 2), loggedExerciseId: 2).Should().Be(120);
        // A3 logged (B only had 2 planned sets, so round 3 is A alone) -> A's own 90 s.
        SupersetRules.RestAfterWorkingSet(State(3, 2), loggedExerciseId: 1).Should().Be(90);
        // Both rest 0 -> stays 0.
        SupersetRules.RestAfterWorkingSet(State(1, 1, aRest: 0, bRest: 0), loggedExerciseId: 2).Should().Be(0);
    }

    [Fact]
    public void Open_block_index_prefers_focused_exercise_then_first_unfinished_block()
    {
        var blocks = SupersetRules.Group(new[]
        {
            new SessionSlot(1, null, 3, 3, 0, 0, 90),
            new SessionSlot(2, 1, 3, 1, 0, 0, 90),
            new SessionSlot(3, 1, 3, 1, 0, 0, 90),
            new SessionSlot(4, null, 3, 0, 0, 0, 90),
        }, s => s.SupersetGroup);

        SupersetRules.OpenBlockIndex(blocks, focusedExerciseId: null).Should().Be(1);
        SupersetRules.OpenBlockIndex(blocks, focusedExerciseId: 3).Should().Be(1);
        SupersetRules.OpenBlockIndex(blocks, focusedExerciseId: 4).Should().Be(2);
    }
}
