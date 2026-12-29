using FluentAssertions;
using Plate.Core.Domain;
using Plate.Web.Features;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Tests;

/// <summary>Custom exercises (SPEC 7 Settings): one user's own, never seen or changed by the other.</summary>
public class CustomExerciseTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task A_created_exercise_is_listed_for_its_owner_only()
    {
        await using var me = new UserScope(fixture, await fixture.CreateUserAsync());
        await using var other = new UserScope(fixture, await fixture.CreateUserAsync());

        var created = await me.Exercises.CreateAsync("Landmine press", Muscle.Shoulders, Equipment.Barbell, [Muscle.Triceps], false, default);

        created.OwnerUserId.Should().Be(me.UserId);
        (await me.Exercises.ListAsync(default)).Should().Contain(e => e.Id == created.Id);
        (await other.Exercises.ListAsync(default)).Should().NotContain(e => e.Id == created.Id);
        (await me.Exercises.ListOwnAsync(default)).Should().ContainSingle().Which.SecondaryMuscles.Should().Equal(Muscle.Triceps);
    }

    [Fact]
    public async Task Names_must_be_new_and_of_a_sensible_length()
    {
        await using var me = new UserScope(fixture, await fixture.CreateUserAsync());
        await me.Exercises.CreateAsync("Landmine press", Muscle.Shoulders, Equipment.Barbell, [], false, default);

        await me.Invoking(s => s.Exercises.CreateAsync("landmine PRESS", Muscle.Chest, Equipment.Other, [], false, default))
            .Should().ThrowAsync<ValidationException>();
        await me.Invoking(s => s.Exercises.CreateAsync("Bench press", Muscle.Chest, Equipment.Barbell, [], false, default))
            .Should().ThrowAsync<ValidationException>("the shared library has one");
        await me.Invoking(s => s.Exercises.CreateAsync("  ", Muscle.Chest, Equipment.Other, [], false, default))
            .Should().ThrowAsync<ValidationException>();
        await me.Invoking(s => s.Exercises.CreateAsync(new string('x', 61), Muscle.Chest, Equipment.Other, [], false, default))
            .Should().ThrowAsync<ValidationException>();
    }

    [Fact]
    public async Task Only_the_owner_can_change_archive_or_delete_and_the_library_is_read_only()
    {
        await using var me = new UserScope(fixture, await fixture.CreateUserAsync());
        await using var other = new UserScope(fixture, await fixture.CreateUserAsync());
        var mine = await me.Exercises.CreateAsync("Landmine press", Muscle.Shoulders, Equipment.Barbell, [], false, default);
        var bench = await me.Db.Exercises.FirstAsync(e => e.Name == "Bench press");

        await other.Invoking(s => s.Exercises.UpdateAsync(mine.Id, "Mine now", Muscle.Back, Equipment.Other, [], false, default)).Should().ThrowAsync<NotFoundException>();
        await other.Invoking(s => s.Exercises.DeleteAsync(mine.Id, default)).Should().ThrowAsync<NotFoundException>();
        await other.Invoking(s => s.Exercises.ArchiveAsync(mine.Id, default)).Should().ThrowAsync<NotFoundException>();
        await me.Invoking(s => s.Exercises.UpdateAsync(bench.Id, "Bench", Muscle.Chest, Equipment.Barbell, [], false, default)).Should().ThrowAsync<NotFoundException>();
        await me.Invoking(s => s.Exercises.DeleteAsync(bench.Id, default)).Should().ThrowAsync<NotFoundException>();
        await me.Invoking(s => s.Exercises.ArchiveAsync(bench.Id, default)).Should().ThrowAsync<NotFoundException>();

        await me.Exercises.ArchiveAsync(mine.Id, default);
        (await me.Exercises.ListAsync(default)).Should().NotContain(e => e.Id == mine.Id);
        (await me.Exercises.ListOwnAsync(default)).Should().BeEmpty();
    }

    [Fact]
    public async Task Every_field_of_an_own_exercise_can_be_changed()
    {
        await using var me = new UserScope(fixture, await fixture.CreateUserAsync());
        var mine = await me.Exercises.CreateAsync("Landmine press", Muscle.Shoulders, Equipment.Barbell, [Muscle.Triceps], false, default);

        await me.Exercises.UpdateAsync(mine.Id, " Landmine row ", Muscle.Back, Equipment.Other, [Muscle.Biceps, Muscle.Back, Muscle.Biceps], false, default);

        await using var fresh = new UserScope(fixture, me.UserId);
        var saved = (await fresh.Exercises.ListOwnAsync(default)).Should().ContainSingle().Subject;
        (saved.Name, saved.PrimaryMuscle, saved.Equipment).Should().Be(("Landmine row", Muscle.Back, Equipment.Other));
        saved.SecondaryMuscles.Should().Equal([Muscle.Biceps], "the main muscle isn't also a secondary one");

        await me.Exercises.UpdateAsync(mine.Id, "LANDMINE ROW", Muscle.Back, Equipment.Other, [], false, default); // its own name isn't taken
        await me.Invoking(s => s.Exercises.UpdateAsync(mine.Id, "Bench press", Muscle.Back, Equipment.Other, [], false, default)).Should().ThrowAsync<ValidationException>();
        await me.Invoking(s => s.Exercises.UpdateAsync(mine.Id, "Row", (Muscle)99, Equipment.Other, [], false, default)).Should().ThrowAsync<ValidationException>();
    }

    [Fact]
    public async Task An_exercise_is_deleted_only_while_no_workout_or_template_has_it()
    {
        await using var me = new UserScope(fixture, await fixture.CreateUserAsync());
        async Task RefusedAsync(int id)
        {
            (await me.Exercises.IsUsedAsync(id, default)).Should().BeTrue();
            await me.Invoking(s => s.Exercises.DeleteAsync(id, default)).Should().ThrowAsync<ValidationException>().WithMessage("*Archive it instead.");
        }

        var unused = await me.Exercises.CreateAsync("Unused", Muscle.Shoulders, Equipment.Barbell, [], false, default);
        await me.Exercises.DeleteAsync(unused.Id, default);
        (await me.Db.Exercises.AnyAsync(e => e.Id == unused.Id)).Should().BeFalse();

        var planned = await me.Exercises.CreateAsync("Planned", Muscle.Shoulders, Equipment.Barbell, [], false, default);
        var template = new WorkoutTemplate { UserId = me.UserId, Name = "A", Exercises = [new TemplateExercise { ExerciseId = planned.Id }] };
        me.Db.Templates.Add(template);
        await me.Db.SaveChangesAsync();
        await RefusedAsync(planned.Id);
        // Removed from the template a moment ago: Undo can still bring the row back.
        template.Exercises[0].DeletedAt = DateTimeOffset.UtcNow;
        await me.Db.SaveChangesAsync();
        await RefusedAsync(planned.Id);

        var done = await me.Exercises.CreateAsync("Done", Muscle.Shoulders, Equipment.Barbell, [], false, default);
        me.Db.Sessions.Add(new WorkoutSession { UserId = me.UserId, StartedAt = DateTimeOffset.UtcNow, Exercises = [new SessionExercise { ExerciseId = done.Id }] });
        await me.Db.SaveChangesAsync();
        await RefusedAsync(done.Id);
        await me.Exercises.ArchiveAsync(done.Id, default);
        (await me.Exercises.ListOwnAsync(default)).Select(e => e.Name).Should().Equal("Planned");
    }

    [Fact]
    public async Task A_name_of_spaces_is_refused_as_a_name()
    {
        using var app = new AppFactory(fixture);
        var (client, _) = await app.SignedInClientAsync();
        var token = await AppFactory.TokenAsync(client, "/settings/exercises/new");
        var fields = new Dictionary<string, string> { ["name"] = "Sled push", ["primaryMuscle"] = "Quads", ["equipment"] = "Other" };
        await AppFactory.PostAsync(client, "/settings/exercises", token, fields);
        var edit = System.Text.RegularExpressions.Regex.Match(await client.GetStringAsync("/settings/exercises"), "href=\"(/settings/exercises/\\d+)\"").Groups[1].Value;

        fields["name"] = "   ";
        foreach (var path in new[] { "/settings/exercises", edit })
        {
            (await (await AppFactory.PostAsync(client, path, token, fields)).Content.ReadAsStringAsync()).Should().Be("A name is 1 to 60 characters.");
        }
    }
}
