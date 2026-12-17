namespace Plate.Core.Training;

/// <summary>An ordered template or session exercise with its optional superset group id.</summary>
public sealed record OrderedExercise(int Id, int? SupersetGroup);

/// <summary>A contiguous card block: either one standalone exercise (Group is null) or 2+ linked superset exercises.</summary>
public sealed record SupersetBlock<T>(int? Group, IReadOnlyList<T> Items)
{
    public bool IsSuperset => Group is not null && Items.Count >= 2;
}

/// <summary>The live set counts of one session exercise, used to pick the next set and decide when rest starts.</summary>
public sealed record SessionSlot(
    int Id,
    int? SupersetGroup,
    int WorkingSets,
    int LoggedWorking,
    int WarmupSlots,
    int LoggedWarmups,
    int RestSeconds);

/// <summary>The next working set to log inside a block (0-based set index).</summary>
public sealed record NextWorkingSlot(int ExerciseId, int SetIndex);

/// <summary>
/// Pure rules for grouping, editing, swapping and stepping through supersets (SPEC section 7).
/// Contiguous exercises with the same non-null SupersetGroup form one superset; a group with fewer
/// than two live exercises renders as a plain single exercise.
/// </summary>
public static class SupersetRules
{
    /// <summary>Groups contiguous items that share a non-null group id; singleton groups become plain blocks.</summary>
    public static IReadOnlyList<SupersetBlock<T>> Group<T>(IReadOnlyList<T> ordered, Func<T, int?> groupOf)
    {
        var blocks = new List<SupersetBlock<T>>();
        var i = 0;
        while (i < ordered.Count)
        {
            var g = groupOf(ordered[i]);
            if (g is null)
            {
                blocks.Add(new SupersetBlock<T>(null, [ordered[i]]));
                i++;
                continue;
            }

            var j = i + 1;
            while (j < ordered.Count && groupOf(ordered[j]) == g)
            {
                j++;
            }

            var count = j - i;
            if (count >= 2)
            {
                var slice = new List<T>(count);
                for (var k = i; k < j; k++) slice.Add(ordered[k]);
                blocks.Add(new SupersetBlock<T>(g, slice));
            }
            else
            {
                blocks.Add(new SupersetBlock<T>(null, [ordered[i]]));
            }

            i = j;
        }

        return blocks;
    }

    /// <summary>
    /// Cleans group ids after a mutation: contiguous runs of length &lt; 2 become null, and if the same group id
    /// appears in two non-contiguous runs (for example after free reorder), only contiguous runs of length &gt;= 2 survive
    /// with distinct group ids.
    /// </summary>
    public static IReadOnlyList<OrderedExercise> Normalize(IReadOnlyList<OrderedExercise> ordered, int nextUnusedGroupId)
    {
        var result = new List<OrderedExercise>(ordered.Count);
        var seenGroups = new HashSet<int>();
        var nextGroup = Math.Max(1, nextUnusedGroupId);
        var i = 0;
        while (i < ordered.Count)
        {
            var g = ordered[i].SupersetGroup;
            if (g is null)
            {
                result.Add(ordered[i]);
                i++;
                continue;
            }

            var j = i + 1;
            while (j < ordered.Count && ordered[j].SupersetGroup == g)
            {
                j++;
            }

            var count = j - i;
            if (count < 2)
            {
                result.Add(ordered[i] with { SupersetGroup = null });
            }
            else
            {
                var assigned = seenGroups.Add(g.Value) ? g.Value : nextGroup++;
                seenGroups.Add(assigned);
                for (var k = i; k < j; k++)
                {
                    result.Add(ordered[k] with { SupersetGroup = assigned });
                }
            }

            i = j;
        }

        return result;
    }

    /// <summary>
    /// Links <paramref name="exerciseId"/> with the exercise right below it into one contiguous superset.
    /// If either is already in a superset, the neighbour joins it (or two adjacent supersets merge).
    /// </summary>
    public static IReadOnlyList<OrderedExercise> LinkWithNext(IReadOnlyList<OrderedExercise> ordered, int exerciseId, int nextUnusedGroupId)
    {
        var list = ordered.ToList();
        var index = list.FindIndex(e => e.Id == exerciseId);
        if (index < 0 || index >= list.Count - 1)
        {
            return list;
        }

        var a = list[index];
        var b = list[index + 1];
        if (a.SupersetGroup is not null && a.SupersetGroup == b.SupersetGroup)
        {
            return list;
        }

        var groupA = a.SupersetGroup;
        var groupB = b.SupersetGroup;
        var target = groupA ?? groupB ?? Math.Max(1, nextUnusedGroupId);

        list[index] = a with { SupersetGroup = target };
        list[index + 1] = b with { SupersetGroup = target };

        // If b already belonged to another contiguous group, merge its contiguous run into target.
        if (groupB is not null && groupB != target)
        {
            for (var k = index + 2; k < list.Count && list[k].SupersetGroup == groupB; k++)
            {
                list[k] = list[k] with { SupersetGroup = target };
            }
        }

        return Normalize(list, Math.Max(nextUnusedGroupId, target + 1));
    }

    /// <summary>
    /// Removes <paramref name="exerciseId"/> from its superset. If it sat in the middle of a 3+ exercise superset,
    /// it moves right after the superset so the remaining members stay contiguous; a 2-exercise superset dissolves.
    /// </summary>
    public static IReadOnlyList<OrderedExercise> Unlink(IReadOnlyList<OrderedExercise> ordered, int exerciseId, int nextUnusedGroupId)
    {
        var list = ordered.ToList();
        var index = list.FindIndex(e => e.Id == exerciseId);
        if (index < 0 || list[index].SupersetGroup is null)
        {
            return list;
        }

        var group = list[index].SupersetGroup!.Value;
        var start = index;
        while (start > 0 && list[start - 1].SupersetGroup == group) start--;
        var end = index;
        while (end < list.Count - 1 && list[end + 1].SupersetGroup == group) end++;

        var unlinked = list[index] with { SupersetGroup = null };
        if (index > start && index < end)
        {
            // Middle of a 3+ group: place immediately after the group so the remaining members stay linked.
            list.RemoveAt(index);
            list.Insert(end, unlinked);
        }
        else
        {
            list[index] = unlinked;
        }

        return Normalize(list, nextUnusedGroupId);
    }

    /// <summary>
    /// Moves an exercise up (-1) or down (+1). Inside a superset it swaps with its adjacent partner;
    /// at a superset boundary it moves the entire superset block as a unit; a standalone exercise jumps over
    /// an adjacent superset block so supersets are never split by Move up / Move down.
    /// </summary>
    public static (IReadOnlyList<OrderedExercise> Items, bool Moved) Move(IReadOnlyList<OrderedExercise> ordered, int exerciseId, int direction)
    {
        var step = Math.Sign(direction);
        if (step == 0) return (ordered, false);

        var list = ordered.ToList();
        var index = list.FindIndex(e => e.Id == exerciseId);
        if (index < 0) return (ordered, false);

        var blocks = Group(list, e => e.SupersetGroup);
        var blockIndex = -1;
        var offsetInBlock = -1;
        for (var b = 0; b < blocks.Count; b++)
        {
            for (var k = 0; k < blocks[b].Items.Count; k++)
            {
                if (blocks[b].Items[k].Id == exerciseId)
                {
                    blockIndex = b;
                    offsetInBlock = k;
                    break;
                }
            }
            if (blockIndex >= 0) break;
        }

        var block = blocks[blockIndex];
        var nextOffset = offsetInBlock + step;
        if (nextOffset >= 0 && nextOffset < block.Items.Count)
        {
            // Reorder within the same superset block.
            var neighbor = index + step;
            (list[index], list[neighbor]) = (list[neighbor], list[index]);
            return (list, true);
        }

        var targetBlock = blockIndex + step;
        if (targetBlock < 0 || targetBlock >= blocks.Count)
        {
            return (ordered, false);
        }

        // Swap whole blocks so supersets stay intact.
        var blockList = blocks.ToList();
        (blockList[blockIndex], blockList[targetBlock]) = (blockList[targetBlock], blockList[blockIndex]);
        return (blockList.SelectMany(b => b.Items).ToList(), true);
    }

    /// <summary>
    /// Places a swap replacement when the old exercise already has logged sets (SPEC section 7).
    /// Outside a superset, the replacement sits right after the finished old exercise.
    /// Inside a superset, the finished partial exercise leaves the superset and moves just before the block,
    /// while the replacement takes its slot inside the superset.
    /// </summary>
    public static IReadOnlyList<OrderedExercise> AfterSwapWithLoggedSets(
        IReadOnlyList<OrderedExercise> ordered,
        int oldExerciseId,
        int replacementExerciseId)
    {
        var list = ordered.ToList();
        var index = list.FindIndex(e => e.Id == oldExerciseId);
        if (index < 0) return list;

        var old = list[index];
        var blocks = Group(list, e => e.SupersetGroup);
        var inSuperset = blocks.Any(b => b.IsSuperset && b.Items.Any(e => e.Id == oldExerciseId));
        if (!inSuperset)
        {
            list.Insert(index + 1, new OrderedExercise(replacementExerciseId, null));
            return list;
        }

        var group = old.SupersetGroup!.Value;
        var blockStart = index;
        while (blockStart > 0 && list[blockStart - 1].SupersetGroup == group) blockStart--;

        // Replace old in-place inside the superset, and move finished partial old just above the superset block.
        list[index] = new OrderedExercise(replacementExerciseId, group);
        list.Insert(blockStart, old with { SupersetGroup = null });
        return list;
    }

    /// <summary>
    /// Picks the next unlogged working set inside a block.
    /// In a superset this alternates round-robin (fewest logged working sets first, breaking ties by order);
    /// exercises that have finished their planned working sets drop out so uneven set counts finish cleanly.
    /// </summary>
    public static NextWorkingSlot? NextWorkingSet(IReadOnlyList<SessionSlot> block)
    {
        SessionSlot? chosen = null;
        foreach (var slot in block)
        {
            if (slot.LoggedWorking >= slot.WorkingSets)
            {
                continue;
            }

            if (chosen is null || slot.LoggedWorking < chosen.LoggedWorking)
            {
                chosen = slot;
            }
        }

        return chosen is null ? null : new NextWorkingSlot(chosen.Id, chosen.LoggedWorking);
    }

    /// <summary>
    /// Returns the rest seconds to start after logging a working set on <paramref name="loggedExerciseId"/>,
    /// given the block's state AFTER that set is counted in <see cref="SessionSlot.LoggedWorking"/>.
    /// Returns 0 mid-round (when another member still has an unlogged set in the same round),
    /// and the max rest of the round's participants once the round completes.
    /// </summary>
    public static int RestAfterWorkingSet(IReadOnlyList<SessionSlot> block, int loggedExerciseId)
    {
        var logged = block.FirstOrDefault(s => s.Id == loggedExerciseId);
        if (logged is null) return 0;
        if (block.Count < 2) return Math.Max(0, logged.RestSeconds);

        var round = logged.LoggedWorking;
        // Another exercise in the superset still has a planned set in this round: move straight to it, no timer.
        if (block.Any(other => other.Id != loggedExerciseId && other.LoggedWorking < round && other.LoggedWorking < other.WorkingSets))
        {
            return 0;
        }

        // End of round: use the longest rest among exercises that took part in this round.
        return Math.Max(0, block.Where(s => s.Id == loggedExerciseId || s.LoggedWorking >= round).Max(s => s.RestSeconds));
    }

    /// <summary>
    /// Returns the index of the block to show open in an active session: the block containing the focused
    /// exercise if present, else the first block with any unlogged planned working set or warm-up slot, else -1.
    /// </summary>
    public static int OpenBlockIndex(IReadOnlyList<SupersetBlock<SessionSlot>> blocks, int? focusedExerciseId)
    {
        if (focusedExerciseId is { } focus)
        {
            for (var i = 0; i < blocks.Count; i++)
            {
                if (blocks[i].Items.Any(e => e.Id == focus)) return i;
            }
        }

        for (var i = 0; i < blocks.Count; i++)
        {
            if (blocks[i].Items.Any(e => e.LoggedWorking < e.WorkingSets || e.LoggedWarmups < e.WarmupSlots))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>Returns the letter badge for a member inside a superset ("A", "B", "C", ...).</summary>
    public static string MemberLabel(int indexInBlock) =>
        indexInBlock is >= 0 and < 26 ? ((char)('A' + indexInBlock)).ToString() : (indexInBlock + 1).ToString();
}
