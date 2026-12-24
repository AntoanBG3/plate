using Microsoft.EntityFrameworkCore;
using Npgsql;
using Plate.Core.Domain;
using Plate.Core.Text;
using Plate.Web.Data;
using Plate.Web.Features.Training;

namespace Plate.Web.Features.Admin;

/// <summary>An exercise of the shared library as typed in its form, in both languages.</summary>
public record SharedExerciseInput(string? Name, string? NameBg, string? DescriptionBg, Muscle PrimaryMuscle, Equipment Equipment, IReadOnlyList<Muscle> SecondaryMuscles, ExerciseInfo Info);

/// <summary>
/// The exercises everyone has, as the administrator keeps them (SPEC 14.14): adding, changing, archiving and deleting. What
/// users made for themselves can't be reached from here.
/// </summary>
public class SharedExercises(AppDbContext db, AdminAuditLog audit, TimeProvider time)
{
    /// <summary>All of them, archived ones too.</summary>
    public Task<List<Exercise>> ListAsync(CancellationToken ct) => Shared().AsNoTracking().ToListAsync(ct);

    public async Task<Exercise> GetAsync(int id, CancellationToken ct) =>
        await Shared().SingleOrDefaultAsync(e => e.Id == id, ct) ?? throw new NotFoundException("Exercise not found.");

    public async Task<Exercise> AddAsync(SharedExerciseInput input, CancellationToken ct)
    {
        var exercise = new Exercise();
        await SetAsync(exercise, input, ct);
        db.Exercises.Add(exercise);
        await audit.WriteAsync(AuditActions.ExerciseCreate, exercise.Name, null, ct);
        return exercise;
    }

    /// <summary>Changes an exercise for everyone; past workouts and templates that use it show it as it is now.</summary>
    public async Task UpdateAsync(int id, SharedExerciseInput input, CancellationToken ct)
    {
        var exercise = await GetAsync(id, ct);
        if (input.Info.Category != exercise.Category && await IsUsedAsync(id, ct))
        {
            throw new ValidationException("A workout or template uses this exercise, so its kind can't change.");
        }

        var before = exercise.Name;
        await SetAsync(exercise, input, ct);
        await audit.WriteAsync(AuditActions.ExerciseUpdate, exercise.Name, before == exercise.Name ? null : $"was {before}", ct);
    }

    /// <summary>Takes the exercise out of the picker and the catalogue, or puts it back. Workouts and templates keep it.</summary>
    public async Task ArchiveAsync(int id, bool archived, CancellationToken ct)
    {
        var exercise = await GetAsync(id, ct);
        if (exercise.IsArchived == archived)
        {
            return;
        }

        exercise.IsArchived = archived;
        await audit.WriteAsync(archived ? AuditActions.ExerciseArchive : AuditActions.ExerciseRestore, exercise.Name, null, ct);
    }

    /// <summary>
    /// Deletes an exercise an administrator added, as long as nobody uses it. One the app comes with is only archived: the
    /// starter plans point at it, and the next start would add it again.
    /// </summary>
    public async Task DeleteAsync(int id, CancellationToken ct)
    {
        var exercise = await GetAsync(id, ct);
        if (exercise.SeedName is not null)
        {
            throw new ValidationException("This exercise comes with the app, so it can only be archived.");
        }

        var used = new ValidationException("A workout or template uses this exercise. Archive it instead.");
        if (await IsUsedAsync(id, ct))
        {
            throw used;
        }

        db.Exercises.Remove(exercise);
        try
        {
            await audit.WriteAsync(AuditActions.ExerciseDelete, exercise.Name, null, ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
        {
            // Someone added it to a workout after the check above.
            throw used;
        }
    }

    /// <summary>Whether anyone's workout or template has it, counting what can still be brought back with Undo.</summary>
    public async Task<bool> IsUsedAsync(int id, CancellationToken ct) =>
        await db.TemplateExercises.IgnoreQueryFilters().AnyAsync(e => e.ExerciseId == id, ct)
        || await db.SessionExercises.IgnoreQueryFilters().AnyAsync(e => e.ExerciseId == id, ct);

    private IQueryable<Exercise> Shared() => db.Exercises.Where(e => e.OwnerUserId == null);

    private async Task SetAsync(Exercise exercise, SharedExerciseInput input, CancellationToken ct)
    {
        var (name, nameBg) = (ExerciseService.CleanName(input.Name), ExerciseService.CleanName(input.NameBg));
        // A user's own exercise of the same name is not mentioned: the administrator doesn't see those.
        var lower = name.ToLowerInvariant();
        if (await Shared().AnyAsync(e => e.Id != exercise.Id && e.Name.ToLower() == lower, ct))
        {
            throw new ValidationException(new LocalText("There is already an exercise called {0}.", name));
        }

        ExerciseService.SetBody(exercise, input.PrimaryMuscle, input.Equipment, input.SecondaryMuscles);
        ExerciseService.SetInfo(exercise, input.Info with { Description = input.DescriptionBg });
        var descriptionBg = exercise.Description;
        ExerciseService.SetInfo(exercise, input.Info);
        exercise.DescriptionBg = descriptionBg;
        exercise.Name = name;
        exercise.NameBg = nameBg;
        exercise.EditedAt = time.GetUtcNow();
    }
}
