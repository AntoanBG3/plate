using FluentAssertions;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Web.Data;
using Plate.Web.Features.Admin;
using Plate.Web.Features.Programs;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Tests;

/// <summary>
/// tools/demo/seed.sql against the current schema. It names tables and columns itself, so without this a migration that
/// renames one would only be noticed when the demo doesn't start.
/// </summary>
public class DemoSeedTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task The_demo_data_loads_more_than_once_and_ends_today()
    {
        var user = await AddAccountAsync("demo@plate.local");
        var trainer = await AddAccountAsync("trainer@plate.local");
        var empty = await AddAccountAsync("student2@plate.local");
        await using var db = fixture.CreateContext(user);
        var seed = await File.ReadAllTextAsync(Path.Combine(RepoPaths.Root, "tools", "demo", "seed.sql"));

        await db.Database.ExecuteSqlRawAsync(seed);
        await UseTheAppAsync(user, trainer);
        await UseTheEmptyAccountAsync(empty);
        await db.Database.ExecuteSqlRawAsync(seed);

        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Sofia")).DateTime);
        (await db.Profiles.Select(p => p.GoalWeightKg).SingleAsync()).Should().Be(78);
        (await db.Sessions.CountAsync()).Should().Be(20);
        (await db.Sessions.CountAsync(s => s.TemplateId == null)).Should().Be(4, "a run each week, which isn't part of the program");
        (await db.Sets.CountAsync(s => s.DurationSeconds != null && s.WeightKg == 0 && s.Reps == 0)).Should().Be(12);
        (await db.Bodyweights.CountAsync()).Should().Be(29);
        (await db.Bodyweights.MaxAsync(w => w.Date)).Should().Be(today);
        (await db.Bodyweights.Where(w => w.WaistCm != null).OrderBy(w => w.Date).Select(w => w.WaistCm).ToListAsync()).Should().Equal([88.0m, 87.6m, 87.1m, 86.8m], "today's is left to add while showing the app");
        (await db.FoodLog.Select(f => f.Date).Distinct().CountAsync()).Should().Be(29);
        (await db.FoodLog.AnyAsync(f => f.Date == today)).Should().BeTrue();
        (await db.ExerciseSettings.SingleAsync(s => s.BarWeightKg != null)).WeightIncrementKg.Should().Be(5, "the leg press goes up in larger steps");
        (await db.Recipes.Select(r => r.FoodItem.Category).SingleAsync()).Should().Be(FoodCategory.Dishes, "as when a recipe is saved in the app");
        (await db.Recipes.SelectMany(r => r.Ingredients).ToListAsync()).Should().HaveCount(4)
            .And.OnlyContain(i => i.FoodItemId != null, "an ingredient that isn't in the food database is shown as an AI estimate");

        (await db.FoodItems.CountAsync(f => f.OwnerUserId == user && f.Source == FoodSource.Manual && f.Category != null)).Should().Be(2);
        (await db.Exercises.CountAsync(e => e.OwnerUserId == user)).Should().Be(1);
        await EstimatesAreTheOnesTheAppWouldCalculateAsync(db);

        await using var second = fixture.CreateContext(empty);
        (await second.FoodLog.AnyAsync() || await second.Bodyweights.AnyAsync() || await second.FoodItems.AnyAsync(f => f.OwnerUserId == empty)).Should().BeFalse("the second account is shown empty");
        (await second.Profiles.SingleAsync()).Should().Match<UserProfile>(p => p.HeightCm == null && p.Goal == Goal.Maintain && p.GoalChangedOn == null);

        // The trainer's two programs: one followed for the four weeks, one to accept while showing the app.
        await using var demo = new UserScope(fixture, user);
        (await demo.AssignedPrograms.ListAsync(default)).Select(p => (p.Status, p.Workouts)).Should().Equal((AssignmentStatus.Pending, 1), (AssignmentStatus.Accepted, 4));
        (await demo.AssignedPrograms.ListAsync(default)).Select(p => p.NewComments).Should().Equal(0, 1);
        await using var asTrainer = new UserScope(fixture, trainer);
        (await asTrainer.Templates.ListAsync(default)).Should().BeEmpty();
        var people = new List<AssignedPerson>();
        foreach (var program in await asTrainer.Programs.ListAsync(default))
        {
            people.AddRange(await asTrainer.Programs.PeopleAsync(program.Id, default));
            (await asTrainer.Programs.GetAsync(program.Id, default)).Workouts.Should().OnlyContain(w => w.Exercises.Count >= 4);
        }

        people.Select(p => (p.Email, p.Status, p.WorkoutsDone)).Should().BeEquivalentTo(
            [("demo@plate.local", AssignmentStatus.Accepted, 16), ("demo@plate.local", AssignmentStatus.Pending, 0)]);
        (await second.TrainerRequests.SingleAsync()).Status.Should().Be(TrainerRequestStatus.Pending, "the administrator approves it while showing the app");
        (await db.UserRoles.Select(r => r.UserId).ToListAsync()).Should().Equal([trainer], "a role given while showing the app is taken back");
    }

    /// <summary>The weekly estimates are typed into the script, so a change of its food or weight has to change them too.</summary>
    private static async Task EstimatesAreTheOnesTheAppWouldCalculateAsync(AppDbContext db)
    {
        var profile = await db.Profiles.SingleAsync();
        var weighIns = await db.Bodyweights.OrderBy(w => w.Date).Select(w => new WeighIn(w.Date, w.WeightKg)).ToListAsync();
        var intake = await db.FoodLog.GroupBy(f => f.Date).ToDictionaryAsync(g => g.Key, g => g.Sum(f => f.Kcal));
        int? lastAdaptive = null;
        foreach (var stored in await db.MaintenanceEstimates.OrderBy(e => e.CalculatedOn).ToListAsync())
        {
            var day = stored.CalculatedOn;
            var known = weighIns.Where(w => w.Date <= day).ToList();
            var trend = TrendWeight.On(known, day);
            var result = AdaptiveMaintenance.Calculate(new MaintenanceInput(day, profile.InitialMaintenanceKcal, lastAdaptive, known, intake))!;
            var target = GoalTargets.Calculate(result.TdeeKcal, profile, trend, day);
            (stored.EstimatedTdeeKcal, stored.Method, stored.DaysOfData, stored.TargetKcal, stored.TargetProteinG, stored.TrendWeightKg)
                .Should().Be((result.TdeeKcal, result.Method, result.DaysOfData, target.Kcal, target.ProteinG, Math.Round(trend!.Value, 2)), "of {0}", day);
            lastAdaptive = result.Method == MaintenanceMethod.Adaptive ? result.TdeeKcal : lastAdaptive;
        }
    }

    /// <summary>What a demonstration leaves behind: a program accepted, and the trainer role given to the demo account, which made a program.</summary>
    private async Task UseTheAppAsync(string user, string trainer)
    {
        await using var demo = new UserScope(fixture, user);
        await demo.AssignedPrograms.AcceptAsync((await demo.AssignedPrograms.ListAsync(default)).Single(p => p.Status == AssignmentStatus.Pending).Id, default);
        await demo.Programs.CreateAsync("Опит", default);
        demo.Db.Roles.Add(new IdentityRole { Id = "trainer", Name = AppRoles.Trainer, NormalizedName = AppRoles.Trainer.ToUpperInvariant() });
        demo.Db.UserRoles.AddRange(new() { UserId = user, RoleId = "trainer" }, new() { UserId = trainer, RoleId = "trainer" });
        await demo.Db.SaveChangesAsync();
    }

    private async Task UseTheEmptyAccountAsync(string userId)
    {
        await using var db = fixture.CreateContext(userId);
        var profile = await db.Profiles.SingleAsync();
        (profile.HeightCm, profile.Goal, profile.GoalChangedOn) = (170, Goal.Cut, new DateOnly(2026, 1, 1));
        db.Bodyweights.Add(new BodyweightEntry { UserId = userId, Date = new DateOnly(2026, 1, 1), WeightKg = 70 });
        db.FoodLog.Add(new FoodLogEntry { UserId = userId, Date = new DateOnly(2026, 1, 1), Meal = Meal.Lunch, Description = "Супа", Grams = 300, Kcal = 200 });
        await db.TrainerRequests.ExecuteUpdateAsync(r => r.SetProperty(x => x.Status, TrainerRequestStatus.Approved));
        db.FoodItems.Add(new FoodItem { OwnerUserId = userId, Name = "Супа", Source = FoodSource.Manual });
        await db.SaveChangesAsync();
    }

    private async Task<string> AddAccountAsync(string email)
    {
        var id = Guid.NewGuid().ToString();
        await using var db = fixture.CreateContext(id);
        db.Users.Add(new AppUser { Id = id, UserName = email, Email = email, NormalizedUserName = email.ToUpperInvariant(), NormalizedEmail = email.ToUpperInvariant() });
        db.Profiles.Add(new UserProfile { UserId = id, DisplayName = email });
        await db.SaveChangesAsync();
        return id;
    }
}
