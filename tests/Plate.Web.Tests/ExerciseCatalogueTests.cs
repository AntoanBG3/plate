using System.IO.Compression;
using System.Net;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Plate.Core.Domain;
using Plate.Web.Data;
using Plate.Web.Features;
using Plate.Web.Features.Analytics;
using Plate.Web.Features.Export;
using Plate.Web.Features.Training;

namespace Plate.Web.Tests;

/// <summary>The catalogue of exercises, its cardio and stretching with their time, and the photos (SPEC 14.12).</summary>
public class ExerciseCatalogueTests(PostgresFixture fixture) : IDisposable, IClassFixture<PostgresFixture>
{
    private readonly AppFactory app = new(fixture);

    public void Dispose() => app.Dispose();

    // The smallest things ImageSniffer takes for a picture.
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3];
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1];

    private static ExercisePhotos Photos(UserScope s) => new(s.Db, new FixedCurrentUser(s.UserId), TimeProvider.System);

    private static Task<int> IdAsync(UserScope s, string name) => s.Db.Exercises.Where(e => e.Name == name).Select(e => e.Id).SingleAsync();

    private static LogSetInput Set(int slot, decimal kg = 0, int reps = 0, int? seconds = null) =>
        new(Guid.NewGuid(), slot, kg, reps, null, false, null, seconds);

    [Fact]
    public async Task The_library_has_every_kind_with_a_description()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var all = await s.Exercises.ListAsync(default);

        all.Should().OnlyContain(e => e.Description != null);
        all.Select(e => e.Category).Distinct().Should().BeEquivalentTo(Enum.GetValues<ExerciseCategory>());
        all.Should().OnlyContain(e => e.Met != null == (e.Category == ExerciseCategory.Cardio));
    }

    [Fact]
    public async Task A_cardio_exercise_starts_with_a_time_and_logs_one()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var session = await s.Sessions.StartAsync(null, default);
        var running = await s.Sessions.AddExerciseAsync(session.Id, await IdAsync(s, "Running"), default);
        var squat = await s.Sessions.AddExerciseAsync(session.Id, await IdAsync(s, "Squat"), default);

        var planned = await s.Sessions.GetExerciseAsync(running, default);
        (planned.WorkingSets, planned.DurationSeconds).Should().Be((1, 1200));
        (await s.Sessions.GetExerciseAsync(squat, default)).DurationSeconds.Should().BeNull();

        var set = await s.Sessions.LogSetAsync(Set(running, seconds: 1500), default);
        (set.DurationSeconds, set.WeightKg, set.Reps).Should().Be((1500, 0, 0));
        (await s.Sessions.UpdateSetAsync(set.Id, 0, 0, null, 1800, default)).DurationSeconds.Should().Be(1800);

        foreach (var wrong in new[] { Set(running), Set(running, 60, 8), Set(running, seconds: 0), Set(running, seconds: 36001), Set(squat, 60, 8, 30) })
        {
            await s.Invoking(x => x.Sessions.LogSetAsync(wrong, default)).Should().ThrowAsync<ValidationException>();
        }
    }

    [Fact]
    public async Task Swapping_to_another_kind_takes_its_plan()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var session = await s.Sessions.StartAsync(null, default);
        var slot = await s.Sessions.AddExerciseAsync(session.Id, await IdAsync(s, "Squat"), default);

        await s.Sessions.SwapExerciseAsync(slot, await IdAsync(s, "Running"), default);
        var cardio = await s.Sessions.GetExerciseAsync(slot, default);
        (cardio.WorkingSets, cardio.DurationSeconds, cardio.RestSeconds).Should().Be((1, 1200, 60));

        // With a set logged the run stays, and the new exercise comes after it with its own plan.
        await s.Sessions.LogSetAsync(Set(slot, seconds: 600), default);
        var (_, next) = await s.Sessions.SwapExerciseAsync(slot, await IdAsync(s, "Squat"), default);
        next.Should().NotBe(slot);
        var strength = await s.Sessions.GetExerciseAsync(next, default);
        (strength.WorkingSets, strength.DurationSeconds).Should().Be((3, null));
    }

    [Fact]
    public async Task A_template_plans_the_time_and_the_workout_starts_with_it()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var template = await s.Templates.CreateAsync("Run day", default);
        var item = await s.Templates.AddExerciseAsync(template.Id, await IdAsync(s, "Running"), default);

        await s.Templates.UpdateExerciseAsync(item, new TemplateExerciseInput(2, 8, 12, 90, 900), default);
        await s.Invoking(x => x.Templates.UpdateExerciseAsync(item, new TemplateExerciseInput(2, 8, 12, 90), default)).Should().ThrowAsync<ValidationException>("it needs a time");

        var session = await s.Sessions.GetAsync((await s.Sessions.StartAsync(template.Id, default)).Id, default);
        (session.Exercises[0].WorkingSets, session.Exercises[0].DurationSeconds).Should().Be((2, 900));
        (await s.Templates.DuplicateAsync(template.Id, n => n + " 2", default)).Exercises[0].DurationSeconds.Should().Be(900);
    }

    [Fact]
    public async Task Cardio_has_no_progression_and_is_not_muscle_volume()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var analytics = new TrainingAnalytics(s.Db, TimeProvider.System);
        var first = await s.Sessions.StartAsync(null, default);
        await s.Sessions.LogSetAsync(Set(await s.Sessions.AddExerciseAsync(first.Id, await IdAsync(s, "Running"), default), seconds: 1500), default);
        await s.Sessions.LogSetAsync(Set(await s.Sessions.AddExerciseAsync(first.Id, await IdAsync(s, "Leg extension"), default), 40, 10), default);
        await s.Sessions.FinishAsync(first.Id, default);
        var second = await s.Sessions.StartAsync(null, default);
        var again = await s.Sessions.AddExerciseAsync(second.Id, await IdAsync(s, "Running"), default);

        var (suggestions, lastTime) = await analytics.GuidanceAsync(await s.Sessions.GetAsync(second.Id, default), default);

        suggestions[again].Should().BeNull();
        lastTime[again].Should().ContainSingle().Which.DurationSeconds.Should().Be(1500);
        (await analytics.VolumeAsync(default)).Muscles.Single(m => m.Muscle == Muscle.Quads).ThisWeek.Should().Be(1, "only the leg extension is a set for the muscle");
        (await analytics.ExercisesWithHistoryAsync(default)).Select(e => e.Name).Should().Equal("Leg extension");
    }

    [Fact]
    public async Task An_own_exercise_keeps_its_details_and_its_kind_once_used()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var info = new ExerciseInfo(ExerciseCategory.Cardio, " Push the sled. ", "https://example.com/sled", 8);
        var sled = await s.Exercises.CreateAsync("Sled push", Muscle.Quads, Equipment.Other, [], info, default);
        (sled.Category, sled.Description, sled.VideoUrl, sled.Met).Should().Be((ExerciseCategory.Cardio, "Push the sled.", "https://example.com/sled", 8m));

        // Not used yet, so it can become a strength exercise, which has no MET of its own.
        await s.Exercises.UpdateAsync(sled.Id, "Sled push", Muscle.Quads, Equipment.Other, [], info with { Category = ExerciseCategory.Strength }, default);
        (await s.Exercises.GetAsync(sled.Id, default)).Met.Should().BeNull();

        var session = await s.Sessions.StartAsync(null, default);
        await s.Sessions.AddExerciseAsync(session.Id, sled.Id, default);
        await s.Invoking(x => x.Exercises.UpdateAsync(sled.Id, "Sled push", Muscle.Quads, Equipment.Other, [], info, default)).Should().ThrowAsync<ValidationException>();

        foreach (var bad in new[] { "javascript:alert(1)", "http://example.com", "example.com/video", "https://example.com/" + new string('x', 300) })
        {
            await s.Invoking(x => x.Exercises.CreateAsync("Other", Muscle.Quads, Equipment.Other, [], new ExerciseInfo(VideoUrl: bad), default)).Should().ThrowAsync<ValidationException>();
        }
    }

    [Fact]
    public async Task Only_the_owner_sees_and_changes_a_photo()
    {
        await using var me = new UserScope(fixture, await fixture.CreateUserAsync());
        await using var other = new UserScope(fixture, await fixture.CreateUserAsync());
        var mine = await me.Exercises.CreateAsync("Landmine press", Muscle.Shoulders, Equipment.Barbell, [], default);

        await Photos(me).SetAsync(mine.Id, Jpeg, default);
        await Photos(me).SetAsync(mine.Id, Png, default);
        (await Photos(me).GetAsync(mine.Id, default))!.ContentType.Should().Be("image/png", "the second one replaced the first");

        (await Photos(other).GetAsync(mine.Id, default)).Should().BeNull();
        (await Photos(other).UrlAsync(mine.Id, default)).Should().BeNull();
        await other.Invoking(s => Photos(s).SetAsync(mine.Id, Jpeg, default)).Should().ThrowAsync<NotFoundException>();
        await other.Invoking(s => Photos(s).RemoveAsync(mine.Id, default)).Should().ThrowAsync<NotFoundException>();
        var bench = await IdAsync(me, "Bench press");
        await me.Invoking(s => Photos(s).SetAsync(bench, Jpeg, default)).Should().ThrowAsync<NotFoundException>("the library isn't the user's");
        await me.Invoking(s => Photos(s).SetAsync(mine.Id, "<svg/>"u8.ToArray(), default)).Should().ThrowAsync<ValidationException>();
        await me.Invoking(s => Photos(s).SetAsync(mine.Id, [.. Jpeg, .. new byte[ExercisePhoto.MaxBytes]], default)).Should().ThrowAsync<ValidationException>();

        await me.Exercises.DeleteAsync(mine.Id, default);
        (await me.Db.ExercisePhotos.IgnoreQueryFilters().AnyAsync(p => p.ExerciseId == mine.Id)).Should().BeFalse();
    }

    [Fact]
    public async Task The_export_has_the_users_own_photos()
    {
        await using var me = new UserScope(fixture, await fixture.CreateUserAsync());
        await using var other = new UserScope(fixture, await fixture.CreateUserAsync());
        var mine = await me.Exercises.CreateAsync("Landmine press", Muscle.Shoulders, Equipment.Barbell, [], default);
        await Photos(me).SetAsync(mine.Id, Png, default);
        await Photos(other).SetAsync((await other.Exercises.CreateAsync("Sled push", Muscle.Quads, Equipment.Other, [], default)).Id, Jpeg, default);

        using var zip = new ZipArchive(new MemoryStream(await new DataExport(me.Db).ZipAsync(default)));

        var photo = zip.Entries.Should().ContainSingle(e => e.FullName.StartsWith("exercise_photos/")).Subject;
        photo.FullName.Should().Be($"exercise_photos/{mine.Id}.png");
        using var bytes = new MemoryStream();
        await using (var stream = photo.Open())
        {
            await stream.CopyToAsync(bytes);
        }

        bytes.ToArray().Should().Equal(Png);
    }

    [Fact]
    public async Task The_form_saves_a_photo_and_the_exercise_page_shows_it()
    {
        var (client, _) = await app.SignedInUserAsync();
        var token = await AppFactory.TokenAsync(client, "/settings/exercises/new");
        var form = new MultipartFormDataContent
        {
            { new StringContent(token), "__RequestVerificationToken" },
            { new StringContent("Sled push"), "name" },
            { new StringContent("Quads"), "primaryMuscle" },
            { new StringContent("Other"), "equipment" },
            { new StringContent("Cardio"), "category" },
            { new StringContent("8"), "met" },
            { new StringContent("Push the sled."), "description" },
            { new ByteArrayContent(Jpeg), "photo", "sled.jpg" },
        };
        (await client.PostAsync("/settings/exercises", form)).StatusCode.Should().Be(HttpStatusCode.Redirect);

        var id = Regex.Match(await client.GetStringAsync("/settings/exercises"), "/settings/exercises/(\\d+)\"").Groups[1].Value;
        var page = WebUtility.HtmlDecode(await client.GetStringAsync($"/train/exercises/{id}"));
        page.Should().Contain("Push the sled.").And.Contain("Hard · 8 MET");
        var photo = await client.GetAsync(Regex.Match(page, $"/train/exercises/{id}/photo\\?v=\\d+").Value);
        photo.Content.Headers.ContentType!.MediaType.Should().Be("image/jpeg");
        (await photo.Content.ReadAsByteArrayAsync()).Should().Equal(Jpeg);

        var (stranger, _) = await app.SignedInUserAsync();
        (await stranger.GetAsync($"/train/exercises/{id}/photo")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await stranger.GetAsync($"/train/exercises/{id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task An_own_exercise_can_be_changed_after_the_library_gets_its_name()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var own = await s.Exercises.CreateAsync("Tyre flip", Muscle.Back, Equipment.Other, [], new ExerciseInfo(), default);
        s.Db.Exercises.Add(new Exercise { Name = "Tyre flip", Description = "Flip it.", PrimaryMuscle = Muscle.Back, Equipment = Equipment.Other });
        await s.Db.SaveChangesAsync();

        await s.Exercises.UpdateAsync(own.Id, "Tyre flip", Muscle.Back, Equipment.Other, [], new ExerciseInfo(Description: "Lift with the legs."), default);
        (await s.Exercises.GetAsync(own.Id, default)).Description.Should().Be("Lift with the legs.");
        await s.Invoking(x => x.Exercises.CreateAsync("Tyre flip", Muscle.Back, Equipment.Other, [], new ExerciseInfo(), default)).Should().ThrowAsync<ValidationException>();
    }

    [Fact]
    public async Task The_settings_of_a_timed_exercise_have_no_weights()
    {
        var (client, userId) = await app.SignedInUserAsync();
        await using var s = new UserScope(fixture, userId);
        (await client.GetStringAsync($"/train/exercises/{await IdAsync(s, "Leg press")}/settings")).Should().Contain("weightIncrementKg").And.Contain("barWeightKg");
        (await client.GetStringAsync($"/train/exercises/{await IdAsync(s, "Running")}/settings")).Should().Contain("name=\"note\"").And.NotContain("weightIncrementKg").And.NotContain("barWeightKg");
    }

    [Fact]
    public async Task Clearing_the_time_of_a_set_asks_for_a_time_and_not_for_a_weight()
    {
        var (client, userId) = await app.SignedInUserAsync();
        await using var s = new UserScope(fixture, userId);
        var session = await s.Sessions.StartAsync(null, default);
        var running = await s.Sessions.AddExerciseAsync(session.Id, await IdAsync(s, "Running"), default);
        var set = await s.Sessions.LogSetAsync(Set(running, seconds: 1500), default);
        var token = await AppFactory.TokenAsync(client, "/settings/exercises/new");

        var refused = await AppFactory.PostAsync(client, $"/train/sets/{set.Id}/update", token, new() { ["minutes"] = "" });
        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await refused.Content.ReadAsStringAsync()).Should().Contain("Enter a time");
    }

    [Fact]
    public async Task Back_from_an_exercise_only_goes_within_the_app()
    {
        var (client, userId) = await app.SignedInUserAsync();
        await using var s = new UserScope(fixture, userId);
        var id = await IdAsync(s, "Squat");

        (await client.GetStringAsync($"/train/exercises/{id}?returnUrl=%2Ftrain%2Fsessions%2F5")).Should().Contain("href=\"/train/sessions/5\"");
        (await client.GetStringAsync($"/train/exercises/{id}?returnUrl=https%3A%2F%2Fexample.com")).Should().NotContain("example.com");
    }
}
