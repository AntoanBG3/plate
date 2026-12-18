using FluentAssertions;
using Plate.Web.Features;
using Plate.Web.Features.Training;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Tests;

public class TrainingTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private async Task<(UserScope Scope, int TemplateId)> UserWithTemplateAsync()
    {
        var scope = new UserScope(fixture, await fixture.CreateUserAsync());
        var bench = await scope.Db.Exercises.FirstAsync(e => e.Name == "Bench press");
        var row = await scope.Db.Exercises.FirstAsync(e => e.Name == "Barbell row");
        var template = await scope.Templates.CreateAsync("Upper A", default);
        await scope.Templates.AddExerciseAsync(template.Id, bench.Id, default);
        await scope.Templates.AddExerciseAsync(template.Id, row.Id, default);
        return (scope, template.Id);
    }

    [Fact]
    public async Task Repeating_a_set_with_the_same_client_id_does_not_duplicate_it()
    {
        var (s, templateId) = await UserWithTemplateAsync();
        await using var _ = s;
        var session = await s.Sessions.GetAsync((await s.Sessions.StartAsync(templateId, default)).Id, default);
        var input = new LogSetInput(Guid.NewGuid(), session.Exercises[0].Id, 80, 8, null, false, null);

        var first = await s.Sessions.LogSetAsync(input, default);
        var second = await s.Sessions.LogSetAsync(input, default);

        second.Id.Should().Be(first.Id);
        (await s.Db.Sets.CountAsync(x => x.SessionExerciseId == input.SessionExerciseId)).Should().Be(1);
    }

    [Fact]
    public async Task Concurrent_retries_of_the_same_set_store_one_row()
    {
        var (s, templateId) = await UserWithTemplateAsync();
        await using var _ = s;
        var session = await s.Sessions.GetAsync((await s.Sessions.StartAsync(templateId, default)).Id, default);
        var input = new LogSetInput(Guid.NewGuid(), session.Exercises[0].Id, 80, 8, null, false, null);

        // Separate contexts, like separate HTTP requests.
        var scopes = Enumerable.Range(0, 5).Select(_ => new UserScope(fixture, s.UserId)).ToList();
        var results = await Task.WhenAll(scopes.Select(x => x.Sessions.LogSetAsync(input, default)));
        foreach (var x in scopes)
        {
            await x.DisposeAsync();
        }

        results.Select(r => r.Id).Distinct().Should().ContainSingle();
        (await s.Db.Sets.CountAsync(x => x.ClientId == input.ClientId)).Should().Be(1);
    }

    [Fact]
    public async Task Set_numbers_count_warmups_and_working_sets_separately()
    {
        var (s, templateId) = await UserWithTemplateAsync();
        await using var _ = s;
        var session = await s.Sessions.GetAsync((await s.Sessions.StartAsync(templateId, default)).Id, default);
        var exId = session.Exercises[0].Id;

        var w1 = await s.Sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), exId, 40, 10, null, true, null), default);
        var s1 = await s.Sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), exId, 80, 8, null, false, null), default);
        var w2 = await s.Sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), exId, 60, 5, null, true, null), default);
        var s2 = await s.Sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), exId, 80, 8, null, false, null), default);

        new[] { w1.SetNumber, w2.SetNumber, s1.SetNumber, s2.SetNumber }.Should().Equal(1, 2, 1, 2);
    }

    [Fact]
    public async Task Only_one_session_can_be_active()
    {
        var (s, templateId) = await UserWithTemplateAsync();
        await using var _ = s;

        var first = await s.Sessions.StartAsync(templateId, default);
        var second = await s.Sessions.StartAsync(null, default);

        second.Id.Should().Be(first.Id);
        (await s.Db.Sessions.CountAsync(x => x.EndedAt == null)).Should().Be(1);

        await s.Sessions.FinishAsync(first.Id, default);
        var third = await s.Sessions.StartAsync(null, default);
        third.Id.Should().NotBe(first.Id);
    }

    [Fact]
    public async Task Editing_a_template_does_not_change_a_started_session()
    {
        var (s, templateId) = await UserWithTemplateAsync();
        await using var _ = s;
        var template = await s.Templates.GetAsync(templateId, default);
        await s.Templates.UpdateExerciseAsync(template.Exercises[0].Id, new TemplateExerciseInput(4, 6, 10, 180), default);
        await s.ExerciseSettings.SaveAsync(template.Exercises[0].ExerciseId, null, null, 1.25m, default);

        var started = await s.Sessions.StartAsync(templateId, default);
        await s.Templates.UpdateExerciseAsync(template.Exercises[0].Id, new TemplateExerciseInput(5, 3, 5, 240), default);
        await s.ExerciseSettings.SaveAsync(template.Exercises[0].ExerciseId, null, null, 5m, default);

        s.Db.ChangeTracker.Clear();
        var session = await s.Sessions.GetAsync(started.Id, default);
        var ex = session.Exercises[0];
        (ex.WorkingSets, ex.RepMin, ex.RepMax, ex.WeightIncrementKg, ex.RestSeconds).Should().Be((4, 6, 10, 1.25m, 180));
        session.Exercises[1].WeightIncrementKg.Should().Be(2.5m, "an exercise without its own increase falls back to the profile default");
        session.Exercises[1].RestSeconds.Should().Be(120, "an unset rest falls back to the profile default");
    }

    [Fact]
    public async Task Added_exercises_take_their_own_weight_increase_else_the_profiles()
    {
        var (s, templateId) = await UserWithTemplateAsync();
        await using var _ = s;
        var curl = await s.Db.Exercises.FirstAsync(e => e.Name == "Dumbbell curl");
        var squat = await s.Db.Exercises.FirstAsync(e => e.Name == "Squat");
        await s.ExerciseSettings.SaveAsync(curl.Id, null, null, 1m, default);
        await new Plate.Web.Features.Profile.ProfileService(s.Db, TimeProvider.System).UpdateAsync(p => p.DefaultWeightIncrementKg = 5m, default);

        var started = await s.Sessions.StartAsync(null, default);
        await s.Sessions.AddExercisesAsync(started.Id, [curl.Id, squat.Id], default);

        s.Db.ChangeTracker.Clear();
        (await s.Sessions.GetAsync(started.Id, default)).Exercises.Select(e => e.WeightIncrementKg).Should().Equal(1m, 5m);
    }

    [Fact]
    public async Task Changing_an_exercises_increase_later_leaves_past_sessions_alone()
    {
        var (s, templateId) = await UserWithTemplateAsync();
        await using var _ = s;
        var template = await s.Templates.GetAsync(templateId, default);
        var exerciseId = template.Exercises[0].ExerciseId;
        await s.ExerciseSettings.SaveAsync(exerciseId, null, null, 1.25m, default);
        var first = await s.Sessions.StartAsync(templateId, default);
        await s.Sessions.FinishAsync(first.Id, default);

        await s.ExerciseSettings.SaveAsync(exerciseId, null, null, 2m, default);
        var second = await s.Sessions.StartAsync(templateId, default);

        s.Db.ChangeTracker.Clear();
        (await s.Sessions.GetAsync(first.Id, default)).Exercises[0].WeightIncrementKg.Should().Be(1.25m);
        (await s.Sessions.GetAsync(second.Id, default)).Exercises[0].WeightIncrementKg.Should().Be(2m);
    }

    [Fact]
    public async Task Unset_template_and_session_rest_follows_the_profiles_default_rest()
    {
        var (s, templateId) = await UserWithTemplateAsync();
        await using var _ = s;
        var squat = await s.Db.Exercises.FirstAsync(e => e.Name == "Squat");
        await s.Templates.AddExerciseAsync(templateId, squat.Id, default);
        var template = await s.Templates.GetAsync(templateId, default);
        await s.Templates.UpdateExerciseAsync(template.Exercises[0].Id, new TemplateExerciseInput(3, 8, 12, 180), default);
        await s.Templates.UpdateExerciseAsync(template.Exercises[1].Id, new TemplateExerciseInput(3, 8, 12, 0), default);
        await new Plate.Web.Features.Profile.ProfileService(s.Db, TimeProvider.System).UpdateAsync(p => p.DefaultRestSeconds = 90, default);

        var started = await s.Sessions.StartAsync(templateId, default);
        var curl = await s.Db.Exercises.FirstAsync(e => e.Name == "Dumbbell curl");
        await s.Sessions.AddExerciseAsync(started.Id, curl.Id, default);

        s.Db.ChangeTracker.Clear();
        var session = await s.Sessions.GetAsync(started.Id, default);
        session.Exercises.Select(e => e.RestSeconds).Should().Equal(180, 0, 90, 90);

        await s.Templates.UpdateExerciseAsync(template.Exercises[0].Id, new TemplateExerciseInput(3, 8, 12, null), default);
        await s.Sessions.FinishAsync(started.Id, default);
        var next = await s.Sessions.StartAsync(templateId, default);
        s.Db.ChangeTracker.Clear();
        (await s.Sessions.GetAsync(next.Id, default)).Exercises[0].RestSeconds.Should().Be(90, "clearing rest on the template falls back to the profile default");
    }

    [Fact]
    public async Task Unset_template_and_session_sets_follow_the_profiles_default_sets()
    {
        var (s, templateId) = await UserWithTemplateAsync();
        await using var _ = s;
        var template = await s.Templates.GetAsync(templateId, default);
        await s.Templates.UpdateExerciseAsync(template.Exercises[0].Id, new TemplateExerciseInput(5, 8, 12, null), default);
        await new Plate.Web.Features.Profile.ProfileService(s.Db, TimeProvider.System).UpdateAsync(p => p.DefaultWorkingSets = 4, default);

        var started = await s.Sessions.StartAsync(templateId, default);
        var curl = await s.Db.Exercises.FirstAsync(e => e.Name == "Dumbbell curl");
        await s.Sessions.AddExerciseAsync(started.Id, curl.Id, default);

        s.Db.ChangeTracker.Clear();
        var session = await s.Sessions.GetAsync(started.Id, default);
        session.Exercises.Select(e => e.WorkingSets).Should().Equal(5, 4, 4);

        await s.Templates.UpdateExerciseAsync(template.Exercises[0].Id, new TemplateExerciseInput(null, 8, 12, null), default);
        await s.Sessions.FinishAsync(started.Id, default);
        var next = await s.Sessions.StartAsync(templateId, default);
        s.Db.ChangeTracker.Clear();
        (await s.Sessions.GetAsync(next.Id, default)).Exercises[0].WorkingSets.Should().Be(4, "clearing sets on the template falls back to the profile default");
    }

    [Fact]
    public async Task Invalid_template_values_are_rejected()
    {
        var (s, templateId) = await UserWithTemplateAsync();
        await using var _ = s;
        var item = (await s.Templates.GetAsync(templateId, default)).Exercises[0];

        await s.Invoking(x => x.Templates.UpdateExerciseAsync(item.Id, new TemplateExerciseInput(3, 12, 8, 120), default))
            .Should().ThrowAsync<ValidationException>();
        await s.Invoking(x => x.Templates.UpdateExerciseAsync(item.Id, new TemplateExerciseInput(0, 8, 12, 120), default))
            .Should().ThrowAsync<ValidationException>();
        await s.Invoking(x => x.Templates.CreateAsync("   ", default)).Should().ThrowAsync<ValidationException>();
    }

    [Fact]
    public async Task Invalid_sets_are_rejected()
    {
        var (s, templateId) = await UserWithTemplateAsync();
        await using var _ = s;
        var session = await s.Sessions.GetAsync((await s.Sessions.StartAsync(templateId, default)).Id, default);

        await s.Invoking(x => x.Sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), session.Exercises[0].Id, -5, 8, null, false, null), default))
            .Should().ThrowAsync<ValidationException>();
        await s.Invoking(x => x.Sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), session.Exercises[0].Id, 80, 8, 11, false, null), default))
            .Should().ThrowAsync<ValidationException>();
    }

    [Fact]
    public async Task Reordering_and_removing_template_exercises()
    {
        var (s, templateId) = await UserWithTemplateAsync();
        await using var _ = s;
        var items = (await s.Templates.GetAsync(templateId, default)).Exercises;

        await s.Templates.MoveExerciseAsync(items[1].Id, -1, default);
        s.Db.ChangeTracker.Clear();
        (await s.Templates.GetAsync(templateId, default)).Exercises.Select(e => e.Exercise.Name).Should().Equal("Barbell row", "Bench press");

        await s.Templates.RemoveExerciseAsync(items[0].Id, default);
        s.Db.ChangeTracker.Clear();
        (await s.Templates.GetAsync(templateId, default)).Exercises.Select(e => e.Exercise.Name).Should().Equal("Barbell row");
    }

    [Fact]
    public async Task Last_completed_template_ignores_active_and_freestyle_sessions()
    {
        var (s, templateId) = await UserWithTemplateAsync();
        await using var _ = s;
        var other = await s.Templates.CreateAsync("Lower A", default);

        var first = await s.Sessions.StartAsync(templateId, default);
        await s.Sessions.FinishAsync(first.Id, default);
        var freestyle = await s.Sessions.StartAsync(null, default);
        await s.Sessions.FinishAsync(freestyle.Id, default);
        await s.Sessions.StartAsync(other.Id, default);

        (await s.Sessions.LastCompletedTemplateIdAsync(default)).Should().Be(templateId);
    }

    [Fact]
    public async Task Second_weigh_in_on_a_day_overwrites_the_first()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var day = new DateOnly(2026, 10, 2);

        await s.Bodyweights.SetAsync(day, 82.4m, default);
        await s.Bodyweights.SetAsync(day, 82.1m, default);

        (await s.Db.Bodyweights.Where(b => b.Date == day).Select(b => b.WeightKg).ToListAsync()).Should().Equal(82.1m);
        await s.Invoking(x => x.Bodyweights.SetAsync(day, 5, default)).Should().ThrowAsync<ValidationException>();
    }

    [Fact]
    public async Task Archived_pick_rolls_back_the_entire_selection()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var template = await s.Templates.CreateAsync("Partial pick", default);
        var stale = await s.Exercises.CreateAsync("Audit old movement", Plate.Core.Domain.Muscle.Chest, Plate.Core.Domain.Equipment.Other, [], default);
        var good = (await s.Db.Exercises.FirstAsync(e => e.Name == "Bench press")).Id;
        await s.Exercises.ArchiveAsync(stale.Id, default);

        await s.Invoking(x => x.Templates.AddExercisesAsync(template.Id, [good, stale.Id], default))
            .Should().ThrowAsync<NotFoundException>();
        (await s.Db.TemplateExercises.Where(x => x.TemplateId == template.Id).ToListAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Deleting_a_finished_workout_from_history_removes_all_its_rows_completely()
    {
        await using var app = new AppFactory(fixture);
        var (client, email) = await app.SignedInClientAsync();
        await using var system = fixture.CreateContext(null);
        var userId = await system.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync();
        await using var s = new UserScope(fixture, userId);

        var bench = await s.Db.Exercises.FirstAsync(e => e.Name == "Bench press");
        var row = await s.Db.Exercises.FirstAsync(e => e.Name == "Barbell row");
        var template = await s.Templates.CreateAsync("Push A", default);
        await s.Templates.AddExercisesAsync(template.Id, [bench.Id, row.Id], default);

        var session = await s.Sessions.StartAsync(template.Id, default);
        var ex1 = session.Exercises[0].Id;
        var ex2 = session.Exercises[1].Id;
        var set1 = await s.Sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), ex1, 80, 8, null, false, null), default);
        var set2 = await s.Sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), ex1, 40, 10, null, true, null), default);
        var set3 = await s.Sessions.LogSetAsync(new LogSetInput(Guid.NewGuid(), ex2, 60, 10, null, false, null), default);
        // Leave both a soft-deleted set and a soft-deleted exercise inside the finished session.
        await s.Sessions.DeleteSetAsync(set2.Id, default);
        await s.Sessions.RemoveExerciseAsync(ex2, default);
        await s.Sessions.FinishAsync(session.Id, default);

        var historyBefore = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/train/history"));
        historyBefore.Should().Contain("Push A").And.Contain($"/train/sessions/{session.Id}/delete");

        var token = await AppFactory.TokenAsync(client, "/train/history");
        var response = await AppFactory.PostAsync(client, $"/train/sessions/{session.Id}/delete", token, new());
        AppFactory.IsRedirectTo(response, "/train/history").Should().BeTrue();

        // Confirm hard deletion across the session, exercises (including soft-deleted), and sets (including soft-deleted).
        await using var check = fixture.CreateContext(null);
        (await check.Sessions.IgnoreQueryFilters().Where(x => x.Id == session.Id).ToListAsync()).Should().BeEmpty();
        (await check.SessionExercises.IgnoreQueryFilters().Where(x => x.SessionId == session.Id).ToListAsync()).Should().BeEmpty();
        var setIds = new[] { set1.Id, set2.Id, set3.Id };
        (await check.Sets.IgnoreQueryFilters().Where(x => setIds.Contains(x.Id)).ToListAsync()).Should().BeEmpty();

        var historyAfter = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/train/history"));
        historyAfter.Should().NotContain($"/train/sessions/{session.Id}").And.Contain("No workouts yet");

        var progress = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/progress"));
        progress.Should().Contain("No strength data yet").And.Contain("No working sets in the last two weeks.");

        var today = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/today"));
        today.Should().NotContain("Done today");
    }

    [Fact]
    public async Task Today_suggests_the_template_usually_done_on_this_weekday()
    {
        await using var app = new AppFactory(fixture);
        var (client, email) = await app.SignedInClientAsync();
        await using var system = fixture.CreateContext(null);
        var userId = await system.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync();
        await using var s = new UserScope(fixture, userId);

        var push = await s.Templates.CreateAsync("Push Day", default);
        var pull = await s.Templates.CreateAsync("Pull Day", default);
        var legs = await s.Templates.CreateAsync("Legs Day", default);

        var now = DateTimeOffset.UtcNow;
        // User did Legs Day on this weekday for the last two weeks, and Push Day two days ago (so rotation would pick Pull Day).
        s.Db.Sessions.AddRange(
            new Plate.Core.Domain.WorkoutSession { UserId = userId, TemplateId = legs.Id, StartedAt = now.AddDays(-14), EndedAt = now.AddDays(-14).AddHours(1) },
            new Plate.Core.Domain.WorkoutSession { UserId = userId, TemplateId = legs.Id, StartedAt = now.AddDays(-7), EndedAt = now.AddDays(-7).AddHours(1) },
            new Plate.Core.Domain.WorkoutSession { UserId = userId, TemplateId = push.Id, StartedAt = now.AddDays(-2), EndedAt = now.AddDays(-2).AddHours(1) });
        await s.Db.SaveChangesAsync();

        var today = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/today"));
        today.Should().Contain("Legs Day").And.NotContain("Start Pull Day");
    }

    [Fact]
    public async Task Archiving_a_template_from_the_templates_list_hides_it_and_keeps_past_history()
    {
        await using var app = new AppFactory(fixture);
        var (client, email) = await app.SignedInClientAsync();
        await using var system = fixture.CreateContext(null);
        var userId = await system.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync();
        await using var s = new UserScope(fixture, userId);

        var bench = await s.Db.Exercises.FirstAsync(e => e.Name == "Bench press");
        await s.Templates.CreateAsync("Arms 1", default);
        var chest = await s.Templates.CreateAsync("Chest", default);
        await s.Templates.AddExercisesAsync(chest.Id, [bench.Id], default);

        var session = await s.Sessions.StartAsync(chest.Id, default);
        await s.Sessions.FinishAsync(session.Id, default);

        var listBefore = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/train/templates"));
        listBefore.Should().Contain("Arms 1").And.Contain("Chest")
            .And.Contain($"/train/templates/{chest.Id}/archive")
            .And.Contain("Archive template");

        var token = await AppFactory.TokenAsync(client, "/train/templates");
        var response = await AppFactory.PostAsync(client, $"/train/templates/{chest.Id}/archive", token, new());
        AppFactory.IsRedirectTo(response, "/train/templates").Should().BeTrue();

        var listAfter = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/train/templates"));
        listAfter.Should().Contain("Arms 1").And.NotContain($"/train/templates/{chest.Id}");

        var history = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/train/history"));
        history.Should().Contain("Chest").And.NotContain("Freestyle");
    }
}
