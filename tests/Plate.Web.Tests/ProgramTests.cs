using FluentAssertions;
using Plate.Core.Domain;
using Plate.Web.Features;
using Plate.Web.Features.Programs;
using Plate.Web.Features.Training;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Tests;

/// <summary>Trainers' programs (SPEC 14.1): what the trainer makes and sees, and what accepting gives the other person.</summary>
public class ProgramTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private async Task<UserScope> NewUserAsync() => new(fixture, await fixture.CreateUserAsync(), isTrainer: true);

    /// <summary>The same account with nothing loaded yet, like its next request.</summary>
    private UserScope Next(UserScope s) => new(fixture, s.UserId, isTrainer: true);

    private static string EmailOf(UserScope s) => $"{s.UserId}@test";

    private static Task<int> ExerciseIdAsync(UserScope s, string name) => s.Db.Exercises.Where(e => e.Name == name).Select(e => e.Id).SingleAsync();

    /// <summary>Adds a workout with these exercises to a program.</summary>
    private static async Task<int> AddWorkoutAsync(UserScope trainer, int programId, string name, params string[] exercises)
    {
        var workout = await trainer.Programs.AddWorkoutAsync(programId, name, default);
        foreach (var exercise in exercises)
        {
            await trainer.Templates.AddExerciseAsync(workout.Id, await ExerciseIdAsync(trainer, exercise), default);
        }

        return workout.Id;
    }

    /// <summary>A program with "Day 1" (bench press, barbell row) and "Day 2" (deadlift).</summary>
    private static async Task<int> CreateProgramAsync(UserScope trainer)
    {
        var program = await trainer.Programs.CreateAsync("Strength", default);
        await AddWorkoutAsync(trainer, program.Id, "Day 1", "Bench press", "Barbell row");
        await AddWorkoutAsync(trainer, program.Id, "Day 2", "Deadlift");
        return program.Id;
    }

    /// <summary>Assigns the program and returns the assignment's id, as the person finds it.</summary>
    private async Task<int> AssignAsync(UserScope trainer, int programId, UserScope person)
    {
        await using var asTrainer = Next(trainer);
        await asTrainer.Programs.AssignAsync(programId, EmailOf(person), default);
        await using var asPerson = Next(person);
        return (await asPerson.AssignedPrograms.ListAsync(default)).First().Id;
    }

    private async Task<List<WorkoutTemplate>> TemplatesOfAsync(UserScope person)
    {
        await using var s = Next(person);
        return await s.Templates.ListAsync(default);
    }

    /// <summary>Starts a workout from the template and, unless told otherwise, finishes it.</summary>
    private async Task DoWorkoutAsync(UserScope person, int templateId, bool finish = true)
    {
        await using var s = Next(person);
        var session = await s.Sessions.StartAsync(templateId, default);
        if (finish)
        {
            await s.Db.Sessions.Where(x => x.Id == session.Id).ExecuteUpdateAsync(x => x.SetProperty(y => y.EndedAt, DateTimeOffset.UtcNow));
        }
    }

    [Fact]
    public async Task A_programs_workouts_open_in_the_template_editor_but_are_not_among_the_trainers_templates()
    {
        await using var trainer = await NewUserAsync();
        await trainer.Templates.CreateAsync("My own", default);
        var programId = await CreateProgramAsync(trainer);

        await using var next = Next(trainer);
        (await next.Templates.ListAsync(default)).Select(t => t.Name).Should().Equal("My own");
        var workouts = (await next.Programs.GetAsync(programId, default)).Workouts;
        workouts.Select(w => w.Name).Should().Equal("Day 1", "Day 2");
        (await next.Templates.GetAsync(workouts[0].Id, default)).Exercises.Should().HaveCount(2);
        (await next.Programs.ListAsync(default)).Should().Equal(new ProgramListItem(programId, "Strength", 2, 0));
    }

    [Fact]
    public async Task Moving_duplicating_and_removing_a_workout_stays_inside_its_program()
    {
        await using var trainer = await NewUserAsync();
        var a = await trainer.Templates.CreateAsync("A", default);
        await trainer.Templates.CreateAsync("B", default);
        var programId = await CreateProgramAsync(trainer);
        async Task<IEnumerable<string>> Workouts()
        {
            await using var s = Next(trainer);
            return (await s.Programs.GetAsync(programId, default)).Workouts.Select(w => w.Name);
        }

        var day2 = (await trainer.Programs.GetAsync(programId, default)).Workouts[1];
        await trainer.Templates.MoveAsync(day2.Id, -1, default);
        (await Workouts()).Should().Equal("Day 2", "Day 1");

        await trainer.Templates.DuplicateAsync(day2.Id, name => $"{name} (copy)", default);
        (await Workouts()).Should().Equal("Day 2", "Day 1", "Day 2 (copy)");

        await trainer.Templates.ArchiveAsync(day2.Id, default);
        (await Workouts()).Should().Equal("Day 1", "Day 2 (copy)");

        // And the trainer's own templates move among themselves.
        (await TemplatesOfAsync(trainer)).Select(t => t.Name).Should().Equal("A", "B");
        await trainer.Templates.MoveAsync(a.Id, 1, default);
        (await TemplatesOfAsync(trainer)).Select(t => t.Name).Should().Equal("B", "A");
        (await Workouts()).Should().Equal("Day 1", "Day 2 (copy)");
    }

    [Fact]
    public async Task Accepting_copies_the_workouts_to_the_end_of_the_persons_templates()
    {
        await using var trainer = await NewUserAsync();
        await trainer.Db.Profiles.ExecuteUpdateAsync(p => p.SetProperty(x => x.DefaultWorkingSets, 5).SetProperty(x => x.DefaultRestSeconds, 240));
        var program = await trainer.Programs.CreateAsync("Strength", default);
        await AddWorkoutAsync(trainer, program.Id, "Day 2", "Deadlift");
        var day1 = await AddWorkoutAsync(trainer, program.Id, "Day 1", "Bench press", "Barbell row", "Deadlift");
        await trainer.Templates.MoveAsync(day1, -1, default);
        await trainer.Templates.ArchiveAsync(await AddWorkoutAsync(trainer, program.Id, "Removed", "Deadlift"), default);
        var items = (await trainer.Templates.GetAsync(day1, default)).Exercises;
        await trainer.Templates.UpdateExerciseAsync(items[0].Id, new TemplateExerciseInput(4, 6, 10, 180), default);
        await trainer.Templates.LinkWithNextAsync(items[0].Id, default);
        await trainer.Templates.RemoveExerciseAsync(items[2].Id, default);

        await using var person = await NewUserAsync();
        await person.Templates.CreateAsync("My first", default);
        await person.Templates.CreateAsync("My second", default);
        var assignment = await AssignAsync(trainer, program.Id, person);
        (await TemplatesOfAsync(person)).Select(t => t.Name).Should().Equal(["My first", "My second"], "nothing is added before the person accepts");

        await person.AssignedPrograms.AcceptAsync(assignment, default);

        var templates = await TemplatesOfAsync(person);
        templates.Select(t => t.Name).Should().Equal("My first", "My second", "Day 1", "Day 2");
        var copy = templates[2];
        copy.Id.Should().NotBe(day1);
        copy.Exercises.Select(e => (e.Exercise.Name, e.WorkingSets, e.RepMin, e.RepMax, e.RestSeconds)).Should().Equal(
            ("Bench press", 4, 6, 10, 180),
            ("Barbell row", 5, 8, 12, 240)); // What the trainer left empty is the trainer's default, not the person's.
        copy.Exercises.Select(e => e.SupersetGroup).Distinct().Should().ContainSingle().Which.Should().NotBeNull("the superset is kept");

        await using var after = Next(trainer);
        (await after.Programs.GetAsync(program.Id, default)).Workouts.Select(w => (w.Name, w.Exercises.Count)).Should().Equal(("Day 1", 2), ("Day 2", 1));
    }

    [Fact]
    public async Task What_the_person_is_shown_before_accepting_is_what_accepting_gives()
    {
        await using var trainer = await NewUserAsync();
        await trainer.Db.Profiles.ExecuteUpdateAsync(p => p.SetProperty(x => x.DisplayName, "Maria").SetProperty(x => x.DefaultWorkingSets, 5));
        var programId = await CreateProgramAsync(trainer);
        await trainer.Programs.UpdateAsync(programId, "Strength", "  Three times a week  ", default);
        await using var person = await NewUserAsync();
        var assignment = await AssignAsync(trainer, programId, person);

        (await person.AssignedPrograms.ListAsync(default)).Should().Equal(new AssignedProgramListItem(assignment, "Strength", "Maria", 2, AssignmentStatus.Pending));
        var shown = await person.AssignedPrograms.GetAsync(assignment, default);
        (shown.Name, shown.Description, shown.Trainer, shown.Status, shown.WorkoutsDone).Should().Be(("Strength", "Three times a week", "Maria", AssignmentStatus.Pending, 0));
        shown.Workouts.Select(w => w.Name).Should().Equal("Day 1", "Day 2");
        shown.Workouts[0].Exercises.Select(e => (e.Exercise.Name, e.WorkingSets)).Should().Equal(("Bench press", 5), ("Barbell row", 5));

        await person.AssignedPrograms.AcceptAsync(assignment, default);

        await using var next = Next(person);
        (await next.AssignedPrograms.GetAsync(assignment, default)).Status.Should().Be(AssignmentStatus.Accepted);
        (await next.AssignedPrograms.ListAsync(default)).Should().ContainSingle().Which.Status.Should().Be(AssignmentStatus.Accepted);
    }

    [Fact]
    public async Task After_accepting_the_copy_and_the_program_change_separately()
    {
        await using var trainer = await NewUserAsync();
        var programId = await CreateProgramAsync(trainer);
        await using var person = await NewUserAsync();
        await person.AssignedPrograms.AcceptAsync(await AssignAsync(trainer, programId, person), default);

        var day1 = (await trainer.Programs.GetAsync(programId, default)).Workouts[0];
        await trainer.Templates.RenameAsync(day1.Id, "Changed by the trainer", default);
        var copy = (await TemplatesOfAsync(person))[0];
        await person.Templates.RemoveExerciseAsync(copy.Exercises[0].Id, default);

        (await TemplatesOfAsync(person))[0].Name.Should().Be("Day 1");
        await using var next = Next(trainer);
        (await next.Programs.GetAsync(programId, default)).Workouts[0].Exercises.Should().HaveCount(2);
    }

    [Fact]
    public async Task Several_taps_on_accept_copy_the_workouts_once()
    {
        await using var trainer = await NewUserAsync();
        await using var person = await NewUserAsync();
        var assignment = await AssignAsync(trainer, await CreateProgramAsync(trainer), person);

        // Separate contexts, like separate HTTP requests.
        var taps = Enumerable.Range(0, 5).Select(_ => Next(person)).ToList();
        await Task.WhenAll(taps.Select(s => s.AssignedPrograms.AcceptAsync(assignment, default)));
        foreach (var s in taps)
        {
            await s.DisposeAsync();
        }

        (await TemplatesOfAsync(person)).Select(t => t.Name).Should().Equal("Day 1", "Day 2");
    }

    [Fact]
    public async Task A_program_taken_back_during_the_tap_on_accept_isnt_accepted()
    {
        await using var trainer = await NewUserAsync();
        await using var person = await NewUserAsync();
        var program = await CreateProgramAsync(trainer);
        var assignment = await AssignAsync(trainer, program, person);

        // The trainer's removal isn't committed yet, so the tap still finds the assignment and waits to change it.
        await using var remover = Next(trainer);
        await using var transaction = await remover.Db.Database.BeginTransactionAsync();
        await remover.Db.ProgramAssignments.IgnoreQueryFilters().Where(a => a.Id == assignment).ExecuteDeleteAsync();
        await using var next = Next(person);
        var tap = next.Invoking(s => s.AssignedPrograms.AcceptAsync(assignment, default)).Should().ThrowAsync<NotFoundException>();
        await WaitForLockAsync(trainer, tap);

        await transaction.CommitAsync();
        await tap;
        (await TemplatesOfAsync(person)).Should().BeEmpty();
    }

    [Fact]
    public async Task Leaving_during_the_tap_on_accept_cuts_off_the_workouts_it_copies()
    {
        await using var trainer = await NewUserAsync();
        await using var person = await NewUserAsync();
        var program = await CreateProgramAsync(trainer);
        var assignment = await AssignAsync(trainer, program, person);

        // As in the middle of accepting: the status is changed and a workout is copied, but nothing is committed yet.
        await using var accept = Next(person);
        await using var transaction = await accept.Db.Database.BeginTransactionAsync();
        await accept.Db.ProgramAssignments.Where(a => a.Id == assignment).ExecuteUpdateAsync(a => a.SetProperty(x => x.Status, AssignmentStatus.Accepted));
        accept.Db.Templates.Add(new WorkoutTemplate { UserId = person.UserId, AssignmentId = assignment, Name = "Day 1" });
        await accept.Db.SaveChangesAsync();
        await using var next = Next(person);
        var tap = next.AssignedPrograms.DeclineAsync(assignment, default);
        await WaitForLockAsync(trainer, tap);

        await transaction.CommitAsync();
        await tap;
        (await TemplatesOfAsync(person)).Should().ContainSingle().Which.AssignmentId.Should().BeNull();
    }

    [Fact]
    public async Task Without_the_trainer_role_a_programs_workouts_are_closed_and_nobody_trains_from_them()
    {
        await using var trainer = await NewUserAsync();
        await using var person = await NewUserAsync();
        var program = await CreateProgramAsync(trainer);
        var workout = (await trainer.Programs.GetAsync(program, default)).Workouts[0].Id;
        var exercise = (await trainer.Templates.GetAsync(workout, default)).Exercises[0].Id;
        await trainer.Invoking(s => s.Sessions.StartAsync(workout, default)).Should().ThrowAsync<NotFoundException>();

        // The role was taken away; the program and its workouts are still this account's.
        await using var former = new UserScope(fixture, trainer.UserId);
        await former.Invoking(s => s.Templates.GetAsync(workout, default)).Should().ThrowAsync<NotFoundException>();
        await former.Invoking(s => s.Templates.RenameAsync(workout, "Changed", default)).Should().ThrowAsync<NotFoundException>();
        await former.Invoking(s => s.Templates.AddExerciseAsync(workout, 1, default)).Should().ThrowAsync<NotFoundException>();
        await former.Invoking(s => s.Templates.RemoveExerciseAsync(exercise, default)).Should().ThrowAsync<NotFoundException>();
        var own = await former.Templates.CreateAsync("My own", default);
        (await former.Templates.GetAsync(own.Id, default)).Name.Should().Be("My own");
    }

    /// <summary>Waits until a query stands in line for a row another transaction holds, or the task has ended without that.</summary>
    private async Task WaitForLockAsync(UserScope anyone, Task task)
    {
        await using var watcher = Next(anyone);
        while (!task.IsCompleted && !await watcher.Db.Database.SqlQueryRaw<bool>(
            """SELECT EXISTS (SELECT 1 FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock') AS "Value" """).SingleAsync())
        {
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task A_second_tap_on_assign_is_told_that_the_person_has_the_program()
    {
        await using var trainer = await NewUserAsync();
        await using var person = await NewUserAsync();
        var program = await CreateProgramAsync(trainer);

        // The first tap has saved its row and not committed yet, so the second one doesn't see it and waits to save its own.
        await using var first = Next(trainer);
        await using var transaction = await first.Db.Database.BeginTransactionAsync();
        await first.Programs.AssignAsync(program, EmailOf(person), default);
        await using var next = Next(trainer);
        var second = next.Invoking(s => s.Programs.AssignAsync(program, EmailOf(person), default)).Should().ThrowAsync<ValidationException>();
        await WaitForLockAsync(trainer, second);

        await transaction.CommitAsync();
        (await second).WithMessage("*already has this program*");
        await using var after = Next(person);
        (await after.AssignedPrograms.ListAsync(default)).Should().ContainSingle();
    }

    [Fact]
    public async Task A_custom_exercise_of_the_trainers_becomes_one_of_the_persons()
    {
        static Exercise Custom(UserScope owner, string name, Muscle muscle) =>
            new() { OwnerUserId = owner.UserId, Name = name, PrimaryMuscle = muscle, SecondaryMuscles = [Muscle.Abs], Equipment = Equipment.Other };
        await using var trainer = await NewUserAsync();
        trainer.Db.Exercises.AddRange(Custom(trainer, "Sled push", Muscle.Quads), Custom(trainer, "Landmine press", Muscle.Shoulders));
        await trainer.Db.SaveChangesAsync();
        var program = await trainer.Programs.CreateAsync("Strength", default);
        await AddWorkoutAsync(trainer, program.Id, "Day 1", "Sled push", "Landmine press");
        await AddWorkoutAsync(trainer, program.Id, "Day 2", "Sled push");
        await using var person = await NewUserAsync();
        var own = Custom(person, "landmine press", Muscle.Chest);
        person.Db.Exercises.Add(own);
        await person.Db.SaveChangesAsync();

        await person.AssignedPrograms.AcceptAsync(await AssignAsync(trainer, program.Id, person), default);

        await using var next = Next(person);
        var custom = await next.Db.Exercises.Where(e => e.OwnerUserId != null).OrderBy(e => e.Name).ToListAsync();
        custom.Select(e => (e.Name, e.PrimaryMuscle, e.OwnerUserId)).Should().BeEquivalentTo(
            [("landmine press", Muscle.Chest, person.UserId), ("Sled push", Muscle.Quads, person.UserId)], "one they had is reused, the other is made once");
        custom.Single(e => e.Name == "Sled push").SecondaryMuscles.Should().Equal(Muscle.Abs);
        var templates = await next.Templates.ListAsync(default);
        templates[0].Exercises.Select(e => e.Exercise.Name).Should().Equal("Sled push", "landmine press");
        templates[1].Exercises.Select(e => e.ExerciseId).Should().Equal(templates[0].Exercises[0].ExerciseId);
    }

    [Fact]
    public async Task The_trainer_sees_the_answer_and_how_many_of_the_programs_workouts_are_finished()
    {
        await using var trainer = await NewUserAsync();
        var programId = await CreateProgramAsync(trainer);
        await using var person = await NewUserAsync();
        var own = await person.Templates.CreateAsync("My own", default);
        var assignment = await AssignAsync(trainer, programId, person);
        async Task<AssignedPerson> Seen()
        {
            await using var s = Next(trainer);
            return (await s.Programs.PeopleAsync(programId, default)).Should().ContainSingle().Subject;
        }

        (await Seen()).Should().Be(new AssignedPerson(assignment, EmailOf(person), AssignmentStatus.Pending, 0));

        await person.AssignedPrograms.AcceptAsync(assignment, default);
        var copies = (await TemplatesOfAsync(person)).Where(t => t.Id != own.Id).ToList();
        await DoWorkoutAsync(person, copies[0].Id);
        await DoWorkoutAsync(person, copies[1].Id);
        await DoWorkoutAsync(person, own.Id);
        await DoWorkoutAsync(person, copies[0].Id, finish: false);
        (await Seen()).Should().Be(new AssignedPerson(assignment, EmailOf(person), AssignmentStatus.Accepted, 2), "one was from the person's own template and one isn't finished");
        await using (var s = Next(person))
        {
            (await s.AssignedPrograms.GetAsync(assignment, default)).WorkoutsDone.Should().Be(2, "the person sees the same number");
        }

        // Leaving keeps the workouts and hides the number.
        await using (var s = Next(person))
        {
            await s.AssignedPrograms.DeclineAsync(assignment, default);
        }

        (await Seen()).Should().Be(new AssignedPerson(assignment, EmailOf(person), AssignmentStatus.Declined, 0));
        (await TemplatesOfAsync(person)).Should().HaveCount(3);
    }

    [Fact]
    public async Task A_declined_program_disappears_and_can_be_offered_again()
    {
        await using var trainer = await NewUserAsync();
        var programId = await CreateProgramAsync(trainer);
        await using var person = await NewUserAsync();
        var assignment = await AssignAsync(trainer, programId, person);

        await person.AssignedPrograms.DeclineAsync(assignment, default);

        await using (var s = Next(person))
        {
            (await s.AssignedPrograms.ListAsync(default)).Should().BeEmpty();
            await s.Invoking(x => x.AssignedPrograms.GetAsync(assignment, default)).Should().ThrowAsync<NotFoundException>();
            await s.Invoking(x => x.AssignedPrograms.AcceptAsync(assignment, default)).Should().ThrowAsync<NotFoundException>();
        }

        (await TemplatesOfAsync(person)).Should().BeEmpty();
        await using (var s = Next(trainer))
        {
            (await s.Programs.ListAsync(default)).Single().People.Should().Be(0);
        }

        (await AssignAsync(trainer, programId, person)).Should().Be(assignment);
        await using var again = Next(trainer);
        (await again.Programs.PeopleAsync(programId, default)).Single().Status.Should().Be(AssignmentStatus.Pending);
        (await again.Programs.ListAsync(default)).Single().People.Should().Be(1);
    }

    /// <summary>Copies are made only on accepting, so an empty program would stay empty for the person for good.</summary>
    [Fact]
    public async Task A_program_emptied_after_it_was_assigned_cant_be_accepted_until_it_has_exercises_again()
    {
        await using var trainer = await NewUserAsync();
        var program = await trainer.Programs.CreateAsync("Strength", default);
        var workout = await AddWorkoutAsync(trainer, program.Id, "Day 1", "Bench press");
        await using var person = await NewUserAsync();
        var assignment = await AssignAsync(trainer, program.Id, person);
        await trainer.Templates.ArchiveAsync(workout, default);

        await using (var s = Next(person))
        {
            (await s.Invoking(x => x.AssignedPrograms.AcceptAsync(assignment, default)).Should().ThrowAsync<ValidationException>())
                .WithMessage("There are no exercises in this program yet.");
        }

        (await TemplatesOfAsync(person)).Should().BeEmpty();
        await AddWorkoutAsync(trainer, program.Id, "Day 2", "Deadlift");
        await using (var s = Next(person))
        {
            await s.AssignedPrograms.AcceptAsync(assignment, default);
        }

        (await TemplatesOfAsync(person)).Should().ContainSingle().Which.Name.Should().Be("Day 2");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Taking_the_program_away_leaves_the_workouts_the_person_accepted(bool deleteProgram)
    {
        await using var trainer = await NewUserAsync();
        var programId = await CreateProgramAsync(trainer);
        await using var person = await NewUserAsync();
        var assignment = await AssignAsync(trainer, programId, person);
        await person.AssignedPrograms.AcceptAsync(assignment, default);
        await DoWorkoutAsync(person, (await TemplatesOfAsync(person))[0].Id);

        await using (var s = Next(trainer))
        {
            await (deleteProgram ? s.Programs.DeleteAsync(programId, default) : s.Programs.RemovePersonAsync(programId, assignment, default));
        }

        await using var next = Next(person);
        (await next.AssignedPrograms.ListAsync(default)).Should().BeEmpty();
        (await next.Templates.ListAsync(default)).Select(t => (t.Name, t.AssignmentId, t.Exercises.Count)).Should().Equal(("Day 1", null, 2), ("Day 2", null, 1));
        (await next.Sessions.HistoryAsync(HistorySort.Newest, 1, default)).Items.Should().ContainSingle().Which.Name.Should().Be("Day 1");
        await using var after = Next(trainer);
        (await after.Db.Programs.CountAsync()).Should().Be(deleteProgram ? 0 : 1);
        (await after.Db.Templates.CountAsync(t => t.ProgramId != null)).Should().Be(deleteProgram ? 0 : 2);
    }

    [Fact]
    public async Task Assigning_needs_an_exercise_an_existing_account_and_a_person_who_doesnt_have_the_program()
    {
        await using var trainer = await NewUserAsync();
        await using var person = await NewUserAsync();
        var program = await trainer.Programs.CreateAsync("Strength", default);
        async Task RefusedAsync(string? email, string reason) =>
            (await trainer.Invoking(t => t.Programs.AssignAsync(program.Id, email, default)).Should().ThrowAsync<ValidationException>()).WithMessage(reason);

        await RefusedAsync(EmailOf(person), "Add a workout*");
        await AddWorkoutAsync(trainer, program.Id, "Empty");
        await trainer.Templates.ArchiveAsync(await AddWorkoutAsync(trainer, program.Id, "Removed", "Bench press"), default);
        await RefusedAsync(EmailOf(person), "Add a workout*");
        await AddWorkoutAsync(trainer, program.Id, "Day 1", "Bench press");

        await RefusedAsync("nobody@test", "There is no account*nobody@test*");
        await RefusedAsync(null, "Enter a valid email*");
        await RefusedAsync("  ", "Enter a valid email*");

        // Capital letters and spaces around the email don't matter.
        (await trainer.Programs.AssignAsync(program.Id, $"  {EmailOf(person).ToUpperInvariant()} ", default)).Should().Be(EmailOf(person));
        await RefusedAsync(EmailOf(person), "*already has this program*");
        await person.AssignedPrograms.AcceptAsync((await person.AssignedPrograms.ListAsync(default)).Single().Id, default);
        trainer.Db.ChangeTracker.Clear();
        await RefusedAsync(EmailOf(person), "*already has this program*");
    }

    [Fact]
    public async Task Names_and_descriptions_are_checked()
    {
        await using var trainer = await NewUserAsync();
        await trainer.Invoking(t => t.Programs.CreateAsync("  ", default)).Should().ThrowAsync<ValidationException>();
        var program = await trainer.Programs.CreateAsync("  Strength ", default);
        program.Name.Should().Be("Strength");
        await trainer.Invoking(t => t.Programs.UpdateAsync(program.Id, "Strength", new string('a', 501), default)).Should().ThrowAsync<ValidationException>();
        await trainer.Invoking(t => t.Programs.UpdateAsync(program.Id, new string('a', 101), null, default)).Should().ThrowAsync<ValidationException>();

        await trainer.Programs.UpdateAsync(program.Id, "Power", new string('a', 500), default);
        await trainer.Programs.UpdateAsync(program.Id, "Power", "  ", default);

        await using var next = Next(trainer);
        var saved = await next.Programs.GetAsync(program.Id, default);
        (saved.Name, saved.Description).Should().Be(("Power", null));
    }

    [Fact]
    public async Task Another_trainer_cant_see_or_change_the_program()
    {
        await using var trainer = await NewUserAsync();
        var programId = await CreateProgramAsync(trainer);
        await using var person = await NewUserAsync();
        var assignment = await AssignAsync(trainer, programId, person);
        await using var other = await NewUserAsync();
        var othersOwn = await CreateProgramAsync(other);

        (await other.Programs.ListAsync(default)).Select(p => p.Id).Should().Equal(othersOwn);
        await other.Invoking(x => x.Programs.GetAsync(programId, default)).Should().ThrowAsync<NotFoundException>();
        await other.Invoking(x => x.Programs.UpdateAsync(programId, "Mine", null, default)).Should().ThrowAsync<NotFoundException>();
        await other.Invoking(x => x.Programs.DeleteAsync(programId, default)).Should().ThrowAsync<NotFoundException>();
        await other.Invoking(x => x.Programs.AddWorkoutAsync(programId, "Day 3", default)).Should().ThrowAsync<NotFoundException>();
        await other.Invoking(x => x.Programs.AssignAsync(programId, EmailOf(other), default)).Should().ThrowAsync<NotFoundException>();
        await other.Invoking(x => x.Programs.PeopleAsync(programId, default)).Should().ThrowAsync<NotFoundException>();
        await other.Invoking(x => x.Programs.RemovePersonAsync(programId, assignment, default)).Should().ThrowAsync<NotFoundException>();
        // Through a program of their own, an assignment to someone else's is not touched.
        await other.Programs.RemovePersonAsync(othersOwn, assignment, default);

        await using var next = Next(trainer);
        (await next.Programs.GetAsync(programId, default)).Workouts.Should().HaveCount(2);
        (await next.Programs.PeopleAsync(programId, default)).Should().ContainSingle();
    }

    [Fact]
    public async Task Only_the_person_it_was_given_to_can_open_or_answer_an_assignment()
    {
        await using var trainer = await NewUserAsync();
        var programId = await CreateProgramAsync(trainer);
        var workoutId = (await trainer.Programs.GetAsync(programId, default)).Workouts[0].Id;
        await using var person = await NewUserAsync();
        var assignment = await AssignAsync(trainer, programId, person);
        await using var stranger = await NewUserAsync();

        foreach (var other in new[] { stranger, trainer })
        {
            (await other.AssignedPrograms.ListAsync(default)).Should().BeEmpty();
            await other.Invoking(x => x.AssignedPrograms.GetAsync(assignment, default)).Should().ThrowAsync<NotFoundException>();
            await other.Invoking(x => x.AssignedPrograms.AcceptAsync(assignment, default)).Should().ThrowAsync<NotFoundException>();
            await other.Invoking(x => x.AssignedPrograms.DeclineAsync(assignment, default)).Should().ThrowAsync<NotFoundException>();
        }

        // Even the person who has the program can't open or start the trainer's own workout.
        await person.Invoking(x => x.Templates.GetAsync(workoutId, default)).Should().ThrowAsync<NotFoundException>();
        await person.Invoking(x => x.Templates.RenameAsync(workoutId, "Mine", default)).Should().ThrowAsync<NotFoundException>();
        await person.Invoking(x => x.Sessions.StartAsync(workoutId, default)).Should().ThrowAsync<NotFoundException>();
        (await person.AssignedPrograms.GetAsync(assignment, default)).Status.Should().Be(AssignmentStatus.Pending);
    }

    [Fact]
    public async Task A_comment_reaches_everyone_with_the_program_or_only_the_person_it_is_for()
    {
        await using var trainer = await NewUserAsync();
        await using var ivan = await NewUserAsync();
        await using var maria = await NewUserAsync();
        var program = await CreateProgramAsync(trainer);
        var (ivans, marias) = (await AssignAsync(trainer, program, ivan), await AssignAsync(trainer, program, maria));

        await trainer.Programs.CommentAsync(program, "  Warm up first  ", null, default);
        await trainer.Programs.CommentAsync(program, "Keep your back straight", ivans, default);

        (await trainer.Programs.CommentsAsync(program, default)).Select(c => (c.Text, c.Email)).Should().Equal(
            ("Keep your back straight", EmailOf(ivan)), ("Warm up first", null));
        (await ivan.AssignedPrograms.GetAsync(ivans, default)).Comments.Select(c => (c.Text, c.ForYou)).Should().Equal(("Keep your back straight", true), ("Warm up first", false));
        (await maria.AssignedPrograms.GetAsync(marias, default)).Comments.Select(c => c.Text).Should().Equal("Warm up first");
        (await maria.AssignedPrograms.ListAsync(default)).Single().NewComments.Should().Be(1);

        var first = (await trainer.Programs.CommentsAsync(program, default))[1].Id;
        await trainer.Programs.DeleteCommentAsync(program, first, default);
        (await maria.AssignedPrograms.GetAsync(marias, default)).Comments.Should().BeEmpty();
    }

    [Fact]
    public async Task Comments_are_new_until_the_page_with_them_was_shown()
    {
        await using var trainer = await NewUserAsync();
        await using var person = await NewUserAsync();
        await using var other = await NewUserAsync();
        var program = await CreateProgramAsync(trainer);
        var (id, others) = (await AssignAsync(trainer, program, person), await AssignAsync(trainer, program, other));
        async Task<(int New, List<(int Id, bool IsNew)> Comments)> LookAsync()
        {
            await using var s = Next(person);
            var comments = (await s.AssignedPrograms.GetAsync(id, default)).Comments.Select(c => (c.Id, c.IsNew)).ToList();
            return ((await s.AssignedPrograms.ListAsync(default)).Single().NewComments, comments);
        }

        await trainer.Programs.CommentAsync(program, "One", null, default);
        await trainer.Programs.CommentAsync(program, "Two", null, default);
        var before = await LookAsync();
        before.New.Should().Be(2);
        (await LookAsync()).New.Should().Be(2, "loading the page isn't reading it");

        // A third comes while the page with two is open.
        await trainer.Programs.CommentAsync(program, "Three", null, default);
        await person.AssignedPrograms.SeenAsync(id, before.Comments[0].Id, default);
        var after = await LookAsync();
        after.New.Should().Be(1);
        after.Comments.Select(c => c.IsNew).Should().Equal(true, false, false);

        // An older page sent late doesn't make the read ones new again, and a comment for someone else marks nothing.
        await using var late = Next(person);
        await late.AssignedPrograms.SeenAsync(id, before.Comments[1].Id, default);
        await trainer.Programs.CommentAsync(program, "Not yours", others, default);
        var notYours = (await trainer.Programs.CommentsAsync(program, default))[0].Id;
        await late.AssignedPrograms.SeenAsync(id, notYours, default);
        (await LookAsync()).New.Should().Be(1);
    }

    [Fact]
    public async Task Only_the_trainer_comments_and_only_on_their_own_program()
    {
        await using var trainer = await NewUserAsync();
        await using var stranger = await NewUserAsync();
        await using var person = await NewUserAsync();
        var (program, others) = (await CreateProgramAsync(trainer), await CreateProgramAsync(stranger));
        var assignment = await AssignAsync(trainer, program, person);
        await trainer.Programs.CommentAsync(program, "Rest two minutes", null, default);
        var comment = (await trainer.Programs.CommentsAsync(program, default)).Single().Id;

        foreach (var s in new[] { stranger, person })
        {
            await s.Invoking(x => x.Programs.CommentAsync(program, "Hello", null, default)).Should().ThrowAsync<NotFoundException>();
            await s.Invoking(x => x.Programs.CommentsAsync(program, default)).Should().ThrowAsync<NotFoundException>();
            await s.Invoking(x => x.Programs.DeleteCommentAsync(program, comment, default)).Should().ThrowAsync<NotFoundException>();
        }

        await stranger.Programs.DeleteCommentAsync(others, comment, default);
        (await trainer.Programs.CommentsAsync(program, default)).Should().ContainSingle("another trainer's program doesn't lead to it");
        await stranger.Invoking(x => x.Programs.CommentAsync(others, "Hello", assignment, default)).Should().ThrowAsync<ValidationException>("the person has another trainer's program");
        await stranger.Invoking(x => x.AssignedPrograms.SeenAsync(assignment, comment, default)).Should().ThrowAsync<NotFoundException>();

        foreach (var text in new[] { null, "  ", new string('x', ProgramComment.MaxTextLength + 1) })
        {
            await trainer.Invoking(x => x.Programs.CommentAsync(program, text, null, default)).Should().ThrowAsync<ValidationException>();
        }

        await person.AssignedPrograms.DeclineAsync(assignment, default);
        await trainer.Invoking(x => x.Programs.CommentAsync(program, "Come back", assignment, default)).Should().ThrowAsync<ValidationException>();
        await using var next = Next(person);
        await next.Invoking(x => x.AssignedPrograms.GetAsync(assignment, default)).Should().ThrowAsync<NotFoundException>("who declined doesn't read them any more");
    }
}
