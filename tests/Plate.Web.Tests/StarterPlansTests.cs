using System.Globalization;
using System.Net;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Plate.Core.Analytics;
using Plate.Core.Domain;
using Plate.Core.Training;
using Plate.Web.Data.Seed;
using Plate.Web.Features;
using Plate.Web.Features.Localization;

namespace Plate.Web.Tests;

public class StarterPlansTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static readonly Muscle[] CoreMuscles =
    [
        Muscle.Chest,
        Muscle.Back,
        Muscle.Quads,
        Muscle.Hamstrings,
        Muscle.Glutes,
        Muscle.Shoulders,
    ];

    [Fact]
    public async Task Every_plan_exercise_resolves_to_a_seeded_exercise()
    {
        await using var db = fixture.CreateContext(null);
        var seeded = await db.Exercises
            .IgnoreQueryFilters()
            .Where(e => e.OwnerUserId == null && !e.IsArchived)
            .Select(e => e.Name)
            .ToHashSetAsync(StringComparer.Ordinal);

        foreach (var plan in StarterPlans.All)
        {
            foreach (var template in plan.Templates)
            {
                foreach (var ex in template.Exercises)
                {
                    seeded.Should().Contain(ex.ExerciseName, $"{plan.Id} / {template.Name} references '{ex.ExerciseName}'");
                }
            }
        }
    }

    [Fact]
    public void Weekly_sets_through_5_3_hit_target_bands_for_all_major_muscles()
    {
        var exercises = ExerciseSeed.All().ToDictionary(e => e.Name, StringComparer.Ordinal);
        var monday = new DateOnly(2026, 10, 5); // Monday of ISO week 41

        Dictionary<Muscle, decimal> SetsForWeek(IEnumerable<StarterTemplate> sessions)
        {
            var volumeSets = new List<VolumeSet>();
            var day = 0;
            foreach (var session in sessions)
            {
                var date = monday.AddDays(day++);
                foreach (var ex in session.Exercises)
                {
                    var seed = exercises[ex.ExerciseName];
                    for (var i = 0; i < ex.WorkingSets; i++)
                    {
                        volumeSets.Add(new VolumeSet(date, seed.PrimaryMuscle, seed.SecondaryMuscles));
                    }
                }
            }

            return WeeklyVolume.Calculate(volumeSets)[IsoWeek.Of(monday)];
        }

        // 2-day plan (A + B): 6 to 20 sets per major muscle
        var plan2 = StarterPlans.Find(StarterPlans.FullBody2Id)!;
        var vol2 = SetsForWeek(plan2.Templates);
        foreach (var muscle in CoreMuscles)
        {
            vol2.GetValueOrDefault(muscle).Should().BeInRange(6m, 20m, $"full-body-2 weekly sets for {muscle}");
        }

        // 3-day alternating plan: both A-B-A and B-A-B weeks hit 10 to 20 sets per major muscle
        var plan3 = StarterPlans.Find(StarterPlans.FullBody3Id)!;
        var vol3Aba = SetsForWeek([plan3.Templates[0], plan3.Templates[1], plan3.Templates[0]]);
        var vol3Bab = SetsForWeek([plan3.Templates[1], plan3.Templates[0], plan3.Templates[1]]);
        foreach (var muscle in CoreMuscles)
        {
            vol3Aba.GetValueOrDefault(muscle).Should().BeInRange(10m, 20m, $"full-body-3 A-B-A weekly sets for {muscle}");
            vol3Bab.GetValueOrDefault(muscle).Should().BeInRange(10m, 20m, $"full-body-3 B-A-B weekly sets for {muscle}");
        }

        // 4-day Upper / Lower plan: 10 to 20 sets per major muscle
        var plan4 = StarterPlans.Find(StarterPlans.UpperLower4Id)!;
        var vol4 = SetsForWeek(plan4.Templates);
        foreach (var muscle in CoreMuscles)
        {
            vol4.GetValueOrDefault(muscle).Should().BeInRange(10m, 20m, $"upper-lower-4 weekly sets for {muscle}");
        }
    }

    [Fact]
    public async Task CreateFromStarterPlanAsync_creates_localized_templates_in_English_and_Bulgarian()
    {
        var localizer = Localizer.Load(RepoPaths.Web);

        await using var enScope = new UserScope(fixture, await fixture.CreateUserAsync());
        var enCreated = await enScope.Templates.CreateFromStarterPlanAsync(StarterPlans.FullBody3Id, s => s, default);
        enCreated.Select(t => t.Name).Should().Equal("Full body A", "Full body B");
        var enLoaded = await enScope.Templates.ListAsync(default);
        enLoaded.Should().HaveCount(2);
        enLoaded[0].Exercises.Select(e => e.Exercise.Name).Should().Equal(
            StarterPlans.Find(StarterPlans.FullBody3Id)!.Templates[0].Exercises.Select(e => e.ExerciseName));
        var squat = enLoaded[0].Exercises[0];
        (squat.WorkingSets, squat.RepMin, squat.RepMax, squat.RestSeconds).Should().Be((4, 8, 12, 120));

        await using var bgScope = new UserScope(fixture, await fixture.CreateUserAsync());
        var originalCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = Localizer.Bulgarian;
            var bgCreated = await bgScope.Templates.CreateFromStarterPlanAsync(StarterPlans.FullBody3Id, s => localizer[s], default);
            bgCreated.Select(t => t.Name).Should().Equal("Цяло тяло А", "Цяло тяло Б");
        }
        finally
        {
            CultureInfo.CurrentUICulture = originalCulture;
        }
    }

    [Fact]
    public async Task Unknown_plan_throws_not_found()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        await s.Invoking(x => x.Templates.CreateFromStarterPlanAsync("missing-plan", n => n, default))
            .Should().ThrowAsync<NotFoundException>();
    }

    [Fact]
    public async Task Plans_page_suggests_two_day_plan_at_65_and_three_day_otherwise()
    {
        await using var app = new AppFactory(fixture);

        var (seniorClient, seniorEmail) = await app.SignedInClientAsync();
        await using (var system = fixture.CreateContext(null))
        {
            var uid = await system.Users.Where(u => u.Email == seniorEmail).Select(u => u.Id).SingleAsync();
            await system.Profiles.IgnoreQueryFilters().Where(p => p.UserId == uid)
                .ExecuteUpdateAsync(p => p.SetProperty(x => x.BirthYear, DateTimeOffset.UtcNow.Year - 65));
        }

        var seniorHtml = WebUtility.HtmlDecode(await seniorClient.GetStringAsync("/train/plans"));
        seniorHtml.Should().Contain($"data-starter-plan=\"{StarterPlans.FullBody2Id}\" data-suggested");
        seniorHtml.Should().NotContain($"data-starter-plan=\"{StarterPlans.FullBody3Id}\" data-suggested");

        var (youngerClient, youngerEmail) = await app.SignedInClientAsync();
        await using (var system = fixture.CreateContext(null))
        {
            var uid = await system.Users.Where(u => u.Email == youngerEmail).Select(u => u.Id).SingleAsync();
            await system.Profiles.IgnoreQueryFilters().Where(p => p.UserId == uid)
                .ExecuteUpdateAsync(p => p.SetProperty(x => x.BirthYear, DateTimeOffset.UtcNow.Year - 64));
        }

        var youngerHtml = WebUtility.HtmlDecode(await youngerClient.GetStringAsync("/train/plans"));
        youngerHtml.Should().Contain($"data-starter-plan=\"{StarterPlans.FullBody3Id}\" data-suggested");
        youngerHtml.Should().NotContain($"data-starter-plan=\"{StarterPlans.FullBody2Id}\" data-suggested");
    }

    [Fact]
    public async Task LastTemplateNoteAsync_returns_latest_finished_note_and_isolates_accounts()
    {
        await using var owner = new UserScope(fixture, await fixture.CreateUserAsync());
        var upperA = await owner.Templates.CreateAsync("Upper A", default);
        var lowerA = await owner.Templates.CreateAsync("Lower A", default);

        // First Upper A session with a note, finished.
        var first = await owner.Sessions.StartAsync(upperA.Id, default);
        await owner.Sessions.SetNotesAsync(first.Id, "Use the narrower bench grip", default);
        await owner.Sessions.FinishAsync(first.Id, default);

        // Lower A session with a different note, finished — must not bleed into Upper A.
        var lower = await owner.Sessions.StartAsync(lowerA.Id, default);
        await owner.Sessions.SetNotesAsync(lower.Id, "Lower note", default);
        await owner.Sessions.FinishAsync(lower.Id, default);

        // Next Upper A session sees the note from the previous finished Upper A.
        var second = await owner.Sessions.StartAsync(upperA.Id, default);
        (await owner.Sessions.LastTemplateNoteAsync(second, default)).Should().Be("Use the narrower bench grip");

        // Second Upper A finishes with NO note -> third Upper A sees null (latest finished had no note).
        await owner.Sessions.FinishAsync(second.Id, default);
        var third = await owner.Sessions.StartAsync(upperA.Id, default);
        (await owner.Sessions.LastTemplateNoteAsync(third, default)).Should().BeNull();
        await owner.Sessions.FinishAsync(third.Id, default);

        // Fourth Upper A after third had a note shows the new note; another account never sees it.
        await owner.Sessions.SetNotesAsync(third.Id, "Drop incline by 2.5 kg", default);
        var fourth = await owner.Sessions.StartAsync(upperA.Id, default);
        (await owner.Sessions.LastTemplateNoteAsync(fourth, default)).Should().Be("Drop incline by 2.5 kg");

        await using var other = new UserScope(fixture, await fixture.CreateUserAsync());
        var otherUpper = await other.Templates.CreateAsync("Upper A", default);
        var otherSession = await other.Sessions.StartAsync(otherUpper.Id, default);
        (await other.Sessions.LastTemplateNoteAsync(otherSession, default)).Should().BeNull();

        // Even passing owner's session object into other's scoped service never returns owner's note.
        (await other.Sessions.LastTemplateNoteAsync(fourth, default)).Should().BeNull();
    }
}
