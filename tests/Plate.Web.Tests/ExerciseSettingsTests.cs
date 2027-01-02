using Plate.Core.Domain;
using FluentAssertions;
using Plate.Web.Features;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Tests;

public class ExerciseSettingsTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Dumbbell_settings_are_private_and_old_queue_rows_default_to_equal_sides()
    {
        await using var a = new UserScope(fixture, await fixture.CreateUserAsync());
        await using var b = new UserScope(fixture, await fixture.CreateUserAsync());
        var squat = await a.Db.Exercises.SingleAsync(e => e.Name == "Bulgarian split squat");
        await a.ExerciseSettings.SaveAsync(squat.Id, null, null, null, default, DumbbellLoad.Total);
        (await b.ExerciseSettings.GetAsync(squat.Id, default)).Should().BeNull();
        var session = await a.Sessions.StartAsync(null, default);
        var slot = await a.Sessions.AddExerciseAsync(session.Id, squat.Id, default);
        await a.ExerciseSettings.SaveAsync(squat.Id, null, null, null, default, DumbbellLoad.PerHand);
        var set = await a.Sessions.LogSetAsync(new(Guid.NewGuid(), slot, 15, 8, null, false, null), default);
        set.RepsRight.Should().Be(8);
        (await a.Db.SessionExercises.SingleAsync()).DumbbellLoad.Should().Be(DumbbellLoad.Total);
        await a.Sessions.UpdateSetAsync(set.Id, 15, 9, null, default, 7);
        set.RepsRight.Should().Be(7);
    }

    [Fact]
    public async Task Notes_are_per_user()
    {
        await using var a = new UserScope(fixture, await fixture.CreateUserAsync());
        await using var b = new UserScope(fixture, await fixture.CreateUserAsync());
        var press = await a.Db.Exercises.FirstAsync(e => e.Name == "Leg press");

        await a.ExerciseSettings.SaveAsync(press.Id, "  seat 4  ", null, null, default);
        await b.ExerciseSettings.SaveAsync(press.Id, "seat 7", 0m, null, default);

        (await a.ExerciseSettings.GetAsync(press.Id, default))!.Note.Should().Be("seat 4");
        var mine = await b.ExerciseSettings.GetAsync(press.Id, default);
        (mine!.Note, mine.BarWeightKg).Should().Be(("seat 7", 0m));
    }

    [Fact]
    public async Task Saving_nothing_removes_the_row()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var squat = await s.Db.Exercises.FirstAsync(e => e.Name == "Squat");
        await s.ExerciseSettings.SaveAsync(squat.Id, "low bar", 20m, null, default);

        await s.ExerciseSettings.SaveAsync(squat.Id, "   ", null, null, default);

        (await s.ExerciseSettings.GetAsync(squat.Id, default)).Should().BeNull();
    }

    [Fact]
    public async Task Long_notes_and_impossible_bars_are_rejected()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var squat = await s.Db.Exercises.FirstAsync(e => e.Name == "Squat");

        await s.Invoking(x => x.ExerciseSettings.SaveAsync(squat.Id, new string('x', 201), null, null, default)).Should().ThrowAsync<ValidationException>();
        await s.Invoking(x => x.ExerciseSettings.SaveAsync(squat.Id, null, 51m, null, default)).Should().ThrowAsync<ValidationException>();
        await s.Invoking(x => x.ExerciseSettings.SaveAsync(squat.Id, null, -1m, null, default)).Should().ThrowAsync<ValidationException>();
    }

    [Theory]
    [InlineData(0.2, false)]
    [InlineData(0.25, true)]
    [InlineData(20, true)]
    [InlineData(20.5, false)]
    public async Task Weight_increase_must_be_within_the_profile_limits(double increment, bool valid)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var squat = await s.Db.Exercises.FirstAsync(e => e.Name == "Squat");

        var save = () => s.ExerciseSettings.SaveAsync(squat.Id, null, null, (decimal)increment, default);

        if (valid)
        {
            await save.Should().NotThrowAsync();
            (await s.ExerciseSettings.GetAsync(squat.Id, default))!.WeightIncrementKg.Should().Be((decimal)increment);
        }
        else
        {
            await save.Should().ThrowAsync<ValidationException>();
        }
    }

    [Fact]
    public async Task A_weight_increase_alone_keeps_the_row_and_clearing_it_falls_back()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var curl = await s.Db.Exercises.FirstAsync(e => e.Name == "Dumbbell curl");

        await s.ExerciseSettings.SaveAsync(curl.Id, null, null, 1m, default);
        var saved = await s.ExerciseSettings.GetAsync(curl.Id, default);
        (saved!.Note, saved.BarWeightKg, saved.WeightIncrementKg).Should().Be((null, null, 1m));

        await s.ExerciseSettings.SaveAsync(curl.Id, "slow", null, null, default);
        (await s.ExerciseSettings.GetAsync(curl.Id, default))!.WeightIncrementKg.Should().BeNull();
    }

    [Fact]
    public async Task Another_users_custom_exercise_is_not_found()
    {
        await using var owner = new UserScope(fixture, await fixture.CreateUserAsync());
        var custom = new Plate.Core.Domain.Exercise { Name = "Secret curl", OwnerUserId = owner.UserId };
        owner.Db.Exercises.Add(custom);
        await owner.Db.SaveChangesAsync();
        await using var other = new UserScope(fixture, await fixture.CreateUserAsync());

        await other.Invoking(x => x.ExerciseSettings.SaveAsync(custom.Id, "mine now", null, null, default)).Should().ThrowAsync<NotFoundException>();
    }

    [Fact]
    public async Task Exercise_lookup_sees_the_library_and_own_exercises_only()
    {
        await using var owner = new UserScope(fixture, await fixture.CreateUserAsync());
        var custom = new Plate.Core.Domain.Exercise { Name = "Secret row", OwnerUserId = owner.UserId };
        owner.Db.Exercises.Add(custom);
        await owner.Db.SaveChangesAsync();
        var squat = await owner.Db.Exercises.FirstAsync(e => e.Name == "Squat");
        await using var other = new UserScope(fixture, await fixture.CreateUserAsync());

        (await owner.Exercises.GetAsync(custom.Id, default)).Name.Should().Be("Secret row");
        (await other.Exercises.GetAsync(squat.Id, default)).Name.Should().Be("Squat");
        await other.Invoking(x => x.Exercises.GetAsync(custom.Id, default)).Should().ThrowAsync<NotFoundException>();
    }

    [Fact]
    public async Task Profile_defaults_to_a_20_kg_bar_and_a_standard_plate_set()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var profile = await s.Db.Profiles.SingleAsync();
        profile.BarWeightKg.Should().Be(20m);
        profile.PlatesKg.Should().Equal(25m, 20m, 15m, 10m, 5m, 2.5m, 1.25m);
    }

    [Fact]
    public async Task Bodyweight_equipment_respects_the_load_switch_on_create_and_edit()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var ex = await s.Exercises.CreateAsync("My crunch", Muscle.Chest, Equipment.Bodyweight, [], false, default);
        ex.BodyweightShare.Should().BeNull();
        await s.Exercises.UpdateAsync(ex.Id, "Crunch variation", Muscle.Chest, Equipment.Bodyweight, [], false, default, bodyweight: true);
        ex.BodyweightShare.Should().Be(1);
        await s.Exercises.UpdateAsync(ex.Id, ex.Name, Muscle.Chest, Equipment.Bodyweight, [], false, default);
        ex.BodyweightShare.Should().BeNull();
    }
}
