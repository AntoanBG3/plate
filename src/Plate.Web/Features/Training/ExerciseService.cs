using Plate.Core.Domain;
using Plate.Core.Training;
using Plate.Web.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Plate.Web.Features.Training;

/// <summary>What the catalogue says about an exercise besides its name, muscles and equipment (SPEC 14.12).</summary>
/// <param name="Met">How hard a cardio exercise is; ignored for the others.</param>
public record ExerciseInfo(ExerciseCategory Category = ExerciseCategory.Strength, string? Description = null, string? VideoUrl = null, decimal? Met = null);

public class ExerciseService(AppDbContext db, ICurrentUser currentUser)
{
    public const int MaxNameLength = 60;

    /// <summary>The shared library plus the user's own exercises, grouped by primary muscle.</summary>
    public async Task<List<Exercise>> ListAsync(CancellationToken ct) =>
        (await db.Exercises.Where(e => !e.IsArchived).ToListAsync(ct))
            .OrderBy(e => e.PrimaryMuscle).ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    /// <summary>The exercises the app comes with, by the name they have in it, also when an administrator calls them something else now.</summary>
    public Task<Dictionary<string, Exercise>> LibraryAsync(CancellationToken ct) =>
        db.Exercises.AsNoTracking().Where(e => e.OwnerUserId == null && e.SeedName != null).ToDictionaryAsync(e => e.SeedName!, ct);

    /// <summary>One exercise from the shared library or the user's own; another user's custom exercise is not found.</summary>
    public async Task<Exercise> GetAsync(int id, CancellationToken ct) =>
        await db.Exercises.SingleOrDefaultAsync(e => e.Id == id, ct) ?? throw new NotFoundException("Exercise not found.");

    /// <summary>The user's own exercises still in use, by name (Settings, custom exercises).</summary>
    public async Task<List<Exercise>> ListOwnAsync(CancellationToken ct) =>
        (await db.Exercises.Where(e => e.OwnerUserId == UserId && !e.IsArchived).ToListAsync(ct))
            .OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    public Task<Exercise> CreateAsync(string name, Muscle primary, Equipment equipment, IReadOnlyList<Muscle> secondary, CancellationToken ct) =>
        CreateAsync(name, primary, equipment, secondary, new ExerciseInfo(), ct);

    public async Task<Exercise> CreateAsync(string name, Muscle primary, Equipment equipment, IReadOnlyList<Muscle> secondary, ExerciseInfo info, CancellationToken ct)
    {
        var exercise = new Exercise { OwnerUserId = UserId };
        await SetAsync(exercise, name, primary, equipment, secondary, ct);
        SetInfo(exercise, info);
        db.Exercises.Add(exercise);
        await db.SaveChangesAsync(ct);
        return exercise;
    }

    /// <summary>Changes the user's own exercise; past workouts and templates that use it show it as it is now.</summary>
    public async Task UpdateAsync(int id, string name, Muscle primary, Equipment equipment, IReadOnlyList<Muscle> secondary, CancellationToken ct)
    {
        await SetAsync(await OwnAsync(id, ct), name, primary, equipment, secondary, ct);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The same with its catalogue details. The kind stays once it is used: its sets are weight and reps or time, not both.</summary>
    public async Task UpdateAsync(int id, string name, Muscle primary, Equipment equipment, IReadOnlyList<Muscle> secondary, ExerciseInfo info, CancellationToken ct)
    {
        var exercise = await OwnAsync(id, ct);
        if (info.Category != exercise.Category && await IsUsedAsync(id, ct))
        {
            throw new ValidationException("A workout or template uses this exercise, so its kind can't change.");
        }

        await SetAsync(exercise, name, primary, equipment, secondary, ct);
        SetInfo(exercise, info);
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

    private async Task SetAsync(Exercise exercise, string name, Muscle primary, Equipment equipment, IReadOnlyList<Muscle> secondary, CancellationToken ct)
    {
        SetBody(exercise, primary, equipment, secondary);
        // One that keeps its name can be changed even if the library has got an exercise called the same since.
        if (CleanName(name) != exercise.Name)
        {
            exercise.Name = await CheckNameAsync(name, exercise.Id, ct);
        }
    }

    /// <summary>What it works and with what. The main muscle isn't repeated among the others.</summary>
    internal static void SetBody(Exercise exercise, Muscle primary, Equipment equipment, IReadOnlyList<Muscle> secondary)
    {
        if (!Enum.IsDefined(primary) || !Enum.IsDefined(equipment) || secondary.Any(m => !Enum.IsDefined(m)))
        {
            throw new ValidationException("Choose a valid muscle and equipment.");
        }

        exercise.PrimaryMuscle = primary;
        exercise.Equipment = equipment;
        exercise.SecondaryMuscles = secondary.Where(m => m != primary).Distinct().ToList();
    }

    internal static void SetInfo(Exercise exercise, ExerciseInfo info)
    {
        if (!Enum.IsDefined(info.Category))
        {
            throw new ValidationException("Choose a valid kind of exercise.");
        }

        var description = info.Description?.Trim();
        if (description?.Length > Exercise.MaxDescriptionLength)
        {
            throw new ValidationException(new Core.Text.LocalText("A description can be at most {0} characters.", Exercise.MaxDescriptionLength));
        }

        var video = info.VideoUrl?.Trim();
        // Only a web page: a link is opened by whoever gets the exercise with a program.
        if (!string.IsNullOrEmpty(video)
            && (video.Length > Exercise.MaxVideoUrlLength || !Uri.TryCreate(video, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ValidationException("Enter the video's full address, starting with https://.");
        }

        var met = info.Category == ExerciseCategory.Cardio ? info.Met ?? TimedExercise.ModerateMet : (decimal?)null;
        if (met is < 1 or > 20)
        {
            throw new ValidationException("Choose how hard the exercise is.");
        }

        exercise.Category = info.Category;
        exercise.Description = string.IsNullOrEmpty(description) ? null : description;
        exercise.VideoUrl = string.IsNullOrEmpty(video) ? null : video;
        exercise.Met = met;
    }

    internal static string CleanName(string? name)
    {
        var clean = name?.Trim() ?? "";
        return clean.Length is 0 or > MaxNameLength
            ? throw new ValidationException(new Core.Text.LocalText("A name is 1 to {0} characters.", MaxNameLength))
            : clean;
    }

    /// <summary>A trimmed name of 1 to 60 characters that no library or own exercise already has.</summary>
    private async Task<string> CheckNameAsync(string? name, int exceptId, CancellationToken ct)
    {
        var clean = CleanName(name);
        var lower = clean.ToLowerInvariant();
        var taken = await db.Exercises.AnyAsync(e => e.Id != exceptId && !e.IsArchived && e.Name.ToLower() == lower, ct);
        if (taken)
        {
            throw new ValidationException(new Core.Text.LocalText("There is already an exercise called {0}.", clean));
        }

        return clean;
    }
}
