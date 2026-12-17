using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Plate.Core.Domain;
using Plate.Web.Features;
using Plate.Web.Features.Export;
using Plate.Web.Features.Training;
using Plate.Web.Features.Undo;
using System.IO.Compression;

namespace Plate.Web.Tests;

/// <summary>Supersets on templates, sessions, swaps, undo, ownership, and data export (SPEC section 7).</summary>
public class SupersetTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static async Task<int> ExerciseIdAsync(UserScope s, string name) =>
        (await s.Db.Exercises.FirstAsync(e => e.Name == name)).Id;

    [Fact]
    public async Task Template_link_unlink_move_reorder_duplicate_and_undo_keep_superset_groups_valid()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var bench = await ExerciseIdAsync(s, "Bench press");
        var row = await ExerciseIdAsync(s, "Barbell row");
        var curl = await ExerciseIdAsync(s, "Barbell curl");
        var pushdown = await ExerciseIdAsync(s, "Triceps pushdown");

        var t = await s.Templates.CreateAsync("Upper", default);
        var e1 = await s.Templates.AddExerciseAsync(t.Id, bench, default);
        var e2 = await s.Templates.AddExerciseAsync(t.Id, row, default);
        var e3 = await s.Templates.AddExerciseAsync(t.Id, curl, default);
        var e4 = await s.Templates.AddExerciseAsync(t.Id, pushdown, default);

        // Link e2 + e3 into a superset.
        await s.Templates.LinkWithNextAsync(e2, default);
        var loaded = await s.Templates.GetAsync(t.Id, default);
        loaded.Exercises.Select(e => e.SupersetGroup).Should().Equal(null, 1, 1, null);

        // Moving standalone e1 down jumps cleanly over the [e2, e3] superset block.
        await s.Templates.MoveExerciseAsync(e1, +1, default);
        s.Db.ChangeTracker.Clear();
        loaded = await s.Templates.GetAsync(t.Id, default);
        loaded.Exercises.Select(e => (e.Id, e.SupersetGroup)).Should().Equal((e2, 1), (e3, 1), (e1, null), (e4, null));

        // Moving e2 down swaps inside the superset.
        await s.Templates.MoveExerciseAsync(e2, +1, default);
        s.Db.ChangeTracker.Clear();
        loaded = await s.Templates.GetAsync(t.Id, default);
        loaded.Exercises.Select(e => (e.Id, e.SupersetGroup)).Should().Equal((e3, 1), (e2, 1), (e1, null), (e4, null));

        // Duplicate preserves SupersetGroup.
        var copy = await s.Templates.DuplicateAsync(t.Id, n => $"{n} (copy)", default);
        s.Db.ChangeTracker.Clear();
        var loadedCopy = await s.Templates.GetAsync(copy.Id, default);
        loadedCopy.Exercises.Select(e => e.SupersetGroup).Should().Equal(1, 1, null, null);

        // Soft-delete e2 and undo restores the superset cleanly.
        await s.Templates.RemoveExerciseAsync(e2, default);
        await new UndoService(s.Db, TimeProvider.System).RestoreAsync(UndoKind.TemplateExercise, e2, default);
        s.Db.ChangeTracker.Clear();
        loaded = await s.Templates.GetAsync(t.Id, default);
        loaded.Exercises.Select(e => (e.Id, e.SupersetGroup)).Should().Equal((e3, 1), (e2, 1), (e1, null), (e4, null));

        // Free reorder splitting e3 and e2 apart clears their broken superset group.
        await s.Templates.ReorderAsync(t.Id, [e3, e1, e2, e4], default);
        s.Db.ChangeTracker.Clear();
        loaded = await s.Templates.GetAsync(t.Id, default);
        loaded.Exercises.Select(e => e.SupersetGroup).Should().Equal(null, null, null, null);

        // Link + unlink pair dissolves both.
        await s.Templates.LinkWithNextAsync(e3, default);
        await s.Templates.UnlinkAsync(e3, default);
        s.Db.ChangeTracker.Clear();
        loaded = await s.Templates.GetAsync(t.Id, default);
        loaded.Exercises.Select(e => e.SupersetGroup).Should().Equal(null, null, null, null);
    }

    [Fact]
    public async Task Session_copies_supersets_handles_swap_and_exports_superset_group()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var bench = await ExerciseIdAsync(s, "Bench press");
        var row = await ExerciseIdAsync(s, "Barbell row");
        var curl = await ExerciseIdAsync(s, "Barbell curl");
        var fly = await ExerciseIdAsync(s, "Cable fly");

        var t = await s.Templates.CreateAsync("Push/Pull", default);
        var te1 = await s.Templates.AddExerciseAsync(t.Id, bench, default);
        var te2 = await s.Templates.AddExerciseAsync(t.Id, row, default);
        await s.Templates.LinkWithNextAsync(te1, default);

        var session = await s.Sessions.StartAsync(t.Id, default);
        session = await s.Sessions.GetAsync(session.Id, default);
        session.Exercises.Select(e => e.SupersetGroup).Should().Equal(1, 1);

        // Swap before logging keeps the replacement in-place inside the superset.
        var secondId = session.Exercises[1].Id;
        var (_, swappedId) = await s.Sessions.SwapExerciseAsync(secondId, curl, default);
        swappedId.Should().Be(secondId);
        session = await s.Sessions.GetAsync(session.Id, default);
        session.Exercises.Select(e => (e.ExerciseId, e.SupersetGroup)).Should().Equal((bench, 1), (curl, 1));

        // Log one set on curl, then swap curl -> fly: partial curl leaves the superset above it, fly takes its superset slot.
        await s.Sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), secondId, 30, 10, null, false, null), default);
        var (_, replacementId) = await s.Sessions.SwapExerciseAsync(secondId, fly, default);
        replacementId.Should().NotBe(secondId);
        s.Db.ChangeTracker.Clear();
        session = await s.Sessions.GetAsync(session.Id, default);
        session.Exercises.Select(e => (e.ExerciseId, e.SupersetGroup))
            .Should().Equal((curl, null), (bench, 1), (fly, 1));

        // Log a set on bench inside the superset and verify templates.csv + sets.csv export superset_group.
        await s.Sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), session.Exercises[1].Id, 80, 8, null, false, null), default);
        var bytes = await new DataExport(s.Db).ZipAsync(default);
        using var zip = new ZipArchive(new MemoryStream(bytes));
        string Read(string name) { using var r = new StreamReader(zip.GetEntry(name)!.Open()); return r.ReadToEnd(); }

        Read("templates.csv").Should().Contain("Push/Pull,false,Bench press,0,1,").And.Contain("Push/Pull,false,Barbell row,1,1,");
        Read("sets.csv").Should().Contain(",Bench press,1,1,1,false,80,8,");
    }

    [Fact]
    public async Task Linking_and_unlinking_refuse_another_users_exercises()
    {
        await using var owner = new UserScope(fixture, await fixture.CreateUserAsync());
        await using var other = new UserScope(fixture, await fixture.CreateUserAsync());
        var bench = await ExerciseIdAsync(owner, "Bench press");
        var row = await ExerciseIdAsync(owner, "Barbell row");

        var t = await owner.Templates.CreateAsync("Mine", default);
        var te1 = await owner.Templates.AddExerciseAsync(t.Id, bench, default);
        await owner.Templates.AddExerciseAsync(t.Id, row, default);
        var session = await owner.Sessions.StartAsync(t.Id, default);
        session = await owner.Sessions.GetAsync(session.Id, default);
        var se1 = session.Exercises[0].Id;

        await FluentActions.Awaiting(() => other.Templates.LinkWithNextAsync(te1, default)).Should().ThrowAsync<NotFoundException>();
        await FluentActions.Awaiting(() => other.Templates.UnlinkAsync(te1, default)).Should().ThrowAsync<NotFoundException>();
        await FluentActions.Awaiting(() => other.Sessions.LinkWithNextAsync(se1, default)).Should().ThrowAsync<NotFoundException>();
        await FluentActions.Awaiting(() => other.Sessions.UnlinkAsync(se1, default)).Should().ThrowAsync<NotFoundException>();
    }
}
