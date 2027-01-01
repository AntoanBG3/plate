using Plate.Core.Domain;
using Plate.Web.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Plate.Web.Features.Training;

public class ExerciseService(AppDbContext db, ICurrentUser currentUser)
{
    public const int MaxNameLength = 60;

    /// <summary>The shared library plus the user's own exercises, grouped by primary muscle.</summary>
    public async Task<List<Exercise>> ListAsync(CancellationToken ct) =>
        (await db.Exercises.Where(e => !e.IsArchived).ToListAsync(ct))
            .OrderBy(e => e.PrimaryMuscle).ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    /// <summary>One exercise from the shared library or the user's own; another user's custom exercise is not found.</summary>
    public async Task<Exercise> GetAsync(int id, CancellationToken ct) =>
        await db.Exercises.SingleOrDefaultAsync(e => e.Id == id, ct) ?? throw new NotFoundException("Exercise not found.");

    /// <summary>The user's own exercises still in use, by name (Settings, custom exercises).</summary>
    public async Task<List<Exercise>> ListOwnAsync(CancellationToken ct) =>
        (await db.Exercises.Where(e => e.OwnerUserId == UserId && !e.IsArchived).ToListAsync(ct))
            .OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    public async Task<Exercise> CreateAsync(string name, Muscle primary, Equipment equipment, IReadOnlyList<Muscle> secondary, bool timed, CancellationToken ct, bool bodyweight = false, bool assisted = false, bool unilateral = false)
    {
        var exercise = new Exercise { OwnerUserId = UserId };
        await SetAsync(exercise, name, primary, equipment, secondary, timed, ct, bodyweight, assisted, unilateral);
        db.Exercises.Add(exercise);
        await db.SaveChangesAsync(ct);
        return exercise;
    }

    /// <summary>Changes the user's own exercise; past workouts and templates that use it show it as it is now,
    /// except that a workout already started keeps counting its sets in repetitions or seconds as before.</summary>
    public async Task UpdateAsync(int id, string name, Muscle primary, Equipment equipment, IReadOnlyList<Muscle> secondary, bool timed, CancellationToken ct, bool bodyweight = false, bool assisted = false, bool unilateral = false)
    {
        await SetAsync(await OwnAsync(id, ct), name, primary, equipment, secondary, timed, ct, bodyweight, assisted, unilateral);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Whether any workout or template has the exercise. It is a foreign key there, so a used exercise can only be archived.
    /// Rows deleted a moment ago count too, since they can still be brought back with Undo.
    /// </summary>
    public async Task<bool> IsUsedAsync(int id, CancellationToken ct) =>
        await db.TemplateExercises.IgnoreQueryFilters([AppDbContext.SoftDeleteFilter]).AnyAsync(e => e.ExerciseId == id, ct)
        || await db.SessionExercises.IgnoreQueryFilters([AppDbContext.SoftDeleteFilter]).AnyAsync(e => e.ExerciseId == id, ct);

    /// <summary>Deletes the user's own exercise for good, as long as nothing uses it.</summary>
    public async Task DeleteAsync(int id, CancellationToken ct)
    {
        var exercise = await OwnAsync(id, ct);
        var used = new ValidationException("A workout or template uses this exercise. Archive it instead.");
        if (await IsUsedAsync(id, ct))
        {
            throw used;
        }

        db.Exercises.Remove(exercise);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
        {
            // Another request added it to a workout after the check above.
            throw used;
        }
    }

    /// <summary>Hides the exercise from the picker; past workouts and templates that use it keep it.</summary>
    public async Task ArchiveAsync(int id, CancellationToken ct)
    {
        var exercise = await OwnAsync(id, ct);
        exercise.IsArchived = true;
        await db.SaveChangesAsync(ct);
    }

    private string UserId => currentUser.UserId ?? throw new InvalidOperationException("No signed-in user.");

    /// <summary>The user's own exercise; the shared library and other users' exercises can't be changed.</summary>
    private async Task<Exercise> OwnAsync(int id, CancellationToken ct) =>
        await db.Exercises.SingleOrDefaultAsync(e => e.Id == id && e.OwnerUserId == UserId && !e.IsArchived, ct)
        ?? throw new NotFoundException("Exercise not found.");

    private async Task SetAsync(Exercise exercise, string name, Muscle primary, Equipment equipment, IReadOnlyList<Muscle> secondary, bool timed, CancellationToken ct, bool bodyweight = false, bool assisted = false, bool unilateral = false)
    {
        if (!Enum.IsDefined(primary) || !Enum.IsDefined(equipment) || secondary.Any(m => !Enum.IsDefined(m)))
        {
            throw new ValidationException("Choose a valid muscle and equipment.");
        }

        exercise.Name = await CheckNameAsync(name, exercise.Id, ct);
        exercise.PrimaryMuscle = primary;
        exercise.Equipment = equipment;
        exercise.IsTimed = timed;
        exercise.IsAssisted = !timed && assisted;
        exercise.IsUnilateral = !timed && unilateral;
        exercise.BodyweightShare = !timed && (bodyweight || assisted || equipment == Equipment.Bodyweight) ? 1m : null;
        exercise.SecondaryMuscles = secondary.Where(m => m != primary).Distinct().ToList();
    }

    /// <summary>A trimmed name of 1 to 60 characters that no library or own exercise already has.</summary>
    private async Task<string> CheckNameAsync(string? name, int exceptId, CancellationToken ct)
    {
        var clean = name?.Trim() ?? "";
        if (clean.Length is 0 or > MaxNameLength)
        {
            throw new ValidationException(new Core.Text.LocalText("A name is 1 to {0} characters.", MaxNameLength));
        }

        var lower = clean.ToLowerInvariant();
        var taken = await db.Exercises.AnyAsync(e => e.Id != exceptId && !e.IsArchived && e.Name.ToLower() == lower, ct);
        if (taken)
        {
            throw new ValidationException(new Core.Text.LocalText("There is already an exercise called {0}.", clean));
        }

        return clean;
    }
}
